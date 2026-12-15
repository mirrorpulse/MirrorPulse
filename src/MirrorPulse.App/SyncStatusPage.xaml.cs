using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Core;
using MirrorPulse.Core.Host;

namespace MirrorPulse.App;

/// <summary>Shows local product state and CfSharp's authoritative sync journal.</summary>
public sealed partial class SyncStatusPage : Page
{
    public SyncStatusPage()
    {
        InitializeComponent();
        if (ProductInfo.Edition.DirectAdapterId is not null)
            ConfigureStorageButton.Visibility = Visibility.Visible;
        Loaded += SyncStatusPage_Loaded;
    }

    private async void SyncStatusPage_Loaded(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async void RefreshButton_Click(object sender, RoutedEventArgs e) => await RefreshAsync(requestPoll: true);

    private async void InspectFile_Click(object sender, RoutedEventArgs e) => await AvailabilityAsync(null);
    private async void PinFile_Click(object sender, RoutedEventArgs e) => await AvailabilityAsync(MirrorPulseControlCommands.PinFile);
    private async void FreeSpace_Click(object sender, RoutedEventArgs e) => await AvailabilityAsync(MirrorPulseControlCommands.FreeSpace);

    private async Task AvailabilityAsync(string? action)
    {
        FilePath.IsEnabled = false;
        foreach (var button in FileActions.Children.OfType<Button>()) button.IsEnabled = false;
        Availability.Text = "Checking file…";
        try
        {
            string result = string.Empty;
            if (action is not null)
            {
                var receipt = await ((App)Application.Current).CurrentWindow.RunOperationAsync(
                    new(Guid.NewGuid(), action, RelativePath: FilePath.Text),
                    action == MirrorPulseControlCommands.PinFile ? "Keeping file offline" : "Freeing space");
                result = receipt.State == "failed"
                    ? "Change declined. Check for pending edits, conflicts or a disabled Adapter. " : receipt.State + " · ";
            }
            var file = await AppControl.Client.InspectNamespaceMemberAsync(FilePath.Text);
            Availability.Text = $"{result}{file.RelativePath} · {file.ContentAvailability ?? "Unknown"} · {file.PinState ?? "Unknown"}";
        }
        catch (Exception)
        {
            Availability.Text = "Could not check availability. Check the file path and Host connection.";
        }
        finally
        {
            FilePath.IsEnabled = true;
            foreach (var button in FileActions.Children.OfType<Button>()) button.IsEnabled = true;
        }
    }

    private void ConfigureStorageButton_Click(object sender, RoutedEventArgs e) =>
        Frame.Navigate(typeof(InstanceConfigurationPage));

    private void NotificationsButton_Click(object sender, RoutedEventArgs e) =>
        Frame.Navigate(typeof(NotificationsPage));

    private long _statusRequest;
    private string? _nextBlocked;

    private void ShowBlocked(ControlBlockedPage page)
    {
        _nextBlocked = page.NextCursor;
        BlockedPanel.Visibility = page.Total == 0 ? Visibility.Collapsed : Visibility.Visible;
        BlockedTitle.Text = $"Blocked local operations · {page.Total}";
        BlockedRows.Text = string.Join(Environment.NewLine, page.Items.Select(item => $"{item.RelativePath} · {item.Reason}"));
        NextBlocked.IsEnabled = true;
        NextBlocked.Visibility = _nextBlocked is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void NextBlocked_Click(object sender, RoutedEventArgs args)
    {
        if (_nextBlocked is not { } cursor) return;
        long version = _statusRequest;
        NextBlocked.IsEnabled = false;
        try
        {
            var page = await AppControl.Client.GetBlockedOperationsAsync(new(Cursor: cursor));
            if (version == _statusRequest) ShowBlocked(page);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (version != _statusRequest) return;
            NextBlocked.IsEnabled = true;
            StatusMessageText.Text = "Could not read the next page. Retry or refresh.";
        }
    }

    private async Task RefreshAsync(bool requestPoll = false)
    {
        long version = ++_statusRequest;
        StatusLoading.Visibility = Visibility.Visible;
        Refresh.IsEnabled = false;
        OfflineNotice.IsOpen = false;
        InstanceStatusList.ItemsSource = null;
        PendingUploadsText.Text = "Pending uploads: —";
        PendingConflictsText.Text = "Pending conflicts: —";
        StatusMessageText.Text = "Reading sync status…";
        BlockedPanel.Visibility = Visibility.Collapsed;
        try
        {
            if (requestPoll)
                await ((App)Application.Current).CurrentWindow.RunOperationAsync(
                    new(Guid.NewGuid(), MirrorPulse.Control.Contracts.MirrorPulseControlCommands.SyncRefresh, Force: true),
                    "Refreshing storage");
            MirrorPulseAppStatusResponse status = await AppControl.Client.GetStatusAsync();
            if (version != _statusRequest) return;
            if (status.Error is not null) throw new InvalidOperationException();
            ShowBlocked(new(status.BlockedLocalOperations?.Select(row =>
                new BlockedOperationItem(row.OperationId, row.RelativePath, row.Reason.ToString())).ToArray() ?? [],
                status.BlockedOperationCount ?? status.BlockedLocalOperations?.Count ?? 0,
                status.BlockedOperationCursor));
            PendingUploadsText.Text = $"Pending uploads: {status.PendingUploads}";
            PendingConflictsText.Text =
                $"Pending conflicts: {status.PendingRemoteConflicts} remote, " +
                $"{status.PendingUploadConflicts} upload";
            var offline = status.Instances.Where(instance => !instance.Enabled).ToArray();
            OfflineNotice.IsOpen = offline.Length > 0;
            OfflineNotice.Message = offline.Length == 0
                ? string.Empty
                : $"{offline.Length} Adapter instance(s) remain visible locally but do not access the remote source. Enable them to resume synchronization.";
            InstanceStatusList.ItemsSource = status.Instances.Select(instance =>
            {
                string checkpoint = instance.CursorFingerprint is not null
                    ? $"Cursor {instance.CursorFingerprint} ({instance.CursorUpdatedAt:yyyy-MM-dd HH:mm})"
                    : "No remote cursor";
                string error = instance.LastErrorCode is null
                    ? string.Empty : $"  ·  Last error: {instance.LastErrorCode}";
                string progress = instance.TransferProgress is null
                    ? string.Empty
                    : $"  ·  {instance.TransferProgress.Operation}: " +
                      (instance.TransferProgress.TotalBytes is null
                          ? $"{instance.TransferProgress.BytesTransferred} bytes"
                          : $"{instance.TransferProgress.BytesTransferred}/{instance.TransferProgress.TotalBytes} bytes");
                string health = instance.HealthIssues is { Count: > 0 }
                    ? "  ·  " + string.Join(" ", instance.HealthIssues.Select(AdapterHealthText.Describe)) : string.Empty;
                string polling = string.Concat((instance.RemotePolling ?? []).Select(poll =>
                    $"  ·  Remote scan: {poll.Phase}" + (poll.Reason is null ? string.Empty : $" ({poll.Reason})") +
                    (poll.NextAttemptAt is { } retry ? $"  ·  Next attempt: {retry.ToLocalTime():g}" : string.Empty)));
                string deployment = instance.Deployment is { } state
                    ? $"Requested {state.DesiredState} ({state.DesiredVersion})  ·  {state.EffectiveState}"
                        + (state.EffectiveVersion is { } version ? $" ({version})" : string.Empty) + DescribeReason(state.Reason)
                    : instance.Phase;
                return $"{instance.DisplayName}  ·  {deployment}  ·  {checkpoint}{progress}{error}{health}{polling}";
            }).ToArray();
            StatusMessageText.Text = status.BackgroundFailures is { Count: > 0 } errors
                ? "Background tasks need attention. " + string.Join(", ", errors)
                : status.Instances.Count == 0
                ? "No Adapter instances are configured."
                : "Cursor values are shown as fingerprints to keep opaque tokens private.";
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (version == _statusRequest) StatusMessageText.Text = "Unable to read sync status. Check the Host and refresh.";
        }
        finally
        {
            if (version == _statusRequest)
            {
                StatusLoading.Visibility = Visibility.Collapsed;
                Refresh.IsEnabled = true;
            }
        }
    }

    private static string DescribeReason(MirrorPulseDeploymentStateReason? reason) => reason switch
    {
        MirrorPulseDeploymentStateReason.ConfigurationRequired => "  ·  Needs configuration",
        MirrorPulseDeploymentStateReason.PackageChangePending => "  ·  Package change pending",
        MirrorPulseDeploymentStateReason.ConfigurationChangePending => "  ·  Configuration change pending",
        MirrorPulseDeploymentStateReason.WorkerNotConnected => "  ·  Waiting for the Worker",
        MirrorPulseDeploymentStateReason.WorkerRestartLimitReached => "  ·  Worker quarantined. Retry from Adapter management.",
        MirrorPulseDeploymentStateReason.WorkerFailed => "  ·  Worker failed",
        _ => string.Empty
    };
}
