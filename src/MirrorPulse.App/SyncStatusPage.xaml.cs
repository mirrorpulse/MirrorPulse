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
        OptionalContent.Track(OfflineNotice, Availability);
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
        ResolvedFilePath.Visibility = Visibility.Collapsed;
        ResolvedFilePath.Text = string.Empty;
        Availability.Text = AppLanguage.Get("Sync.AvailabilityChecking");
        try
        {
            string result = string.Empty;
            if (action is not null)
            {
                var receipt = await ((App)Application.Current).CurrentWindow.RunOperationAsync(
                    new(Guid.NewGuid(), action, RelativePath: FilePath.Text),
                    AppLanguage.Get(action == MirrorPulseControlCommands.PinFile ? "Sync.PinWorking" : "Sync.FreeWorking"));
                result = receipt.State == "failed"
                    ? AppLanguage.Get("Sync.AvailabilityDeclined") : ControlMessageText.DescribeOperationState(receipt.State, AppLanguage.Text);
                result += " · ";
            }
            var file = await AppControl.Client.InspectNamespaceMemberAsync(FilePath.Text);
            Availability.Text = $"{result}{AvailabilityValue(file.ContentAvailability)} · {AvailabilityValue(file.PinState)}";
            ResolvedFilePath.Text = file.RelativePath;
            ResolvedFilePath.Visibility = Visibility.Visible;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Availability.Text = AppLanguage.Get("Sync.AvailabilityFailed");
        }
        finally
        {
            FilePath.IsEnabled = true;
            foreach (var button in FileActions.Children.OfType<Button>()) button.IsEnabled = true;
        }
    }

    private static string AvailabilityValue(string? value) =>
        value is null ? AppLanguage.Get("Sync.Unknown") : AppLanguage.Text.LeftToRight(value);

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
        BlockedTitle.Text = AppLanguage.Format("Sync.BlockedTotal", page.Total);
        // Preserve the cursor and original operation count. Only group identical entries on this page.
        var text = AppLanguage.Text;
        BlockedRows.Text = string.Join(Environment.NewLine, page.Items
            .GroupBy(item => (item.RelativePath, item.Reason))
            .Select(group =>
            {
                var (path, reason) = group.Key;
                string label = text.Strings.GetValueOrDefault("Sync.Blocked." + reason) ?? text.LeftToRight(reason);
                int count = group.Count();
                string suffix = count > 1 ? "  × " + count.ToString("N0", text.Culture) : "";
                return $"{text.LeftToRight(path)} · {label}{suffix}";
            }));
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
            StatusMessageText.Text = AppLanguage.Get("Sync.PageFailed");
        }
    }

    private async Task RefreshAsync(bool requestPoll = false)
    {
        long version = ++_statusRequest;
        StatusLoading.Visibility = Visibility.Visible;
        Refresh.IsEnabled = false;
        OfflineNotice.IsOpen = false;
        InstanceStatusList.ItemsSource = null;
        PendingUploadsText.Text = AppLanguage.Get("Sync.InitialUploads");
        PendingConflictsText.Text = AppLanguage.Get("Sync.InitialRemote");
        StatusMessageText.Text = AppLanguage.Get("Sync.Reading");
        BlockedPanel.Visibility = Visibility.Collapsed;
        try
        {
            if (requestPoll)
                await ((App)Application.Current).CurrentWindow.RunOperationAsync(
                    new(Guid.NewGuid(), MirrorPulseControlCommands.SyncRefresh, Force: true),
                    AppLanguage.Get("Sync.Refreshing"));
            MirrorPulseAppStatusResponse status = await AppControl.Client.GetStatusAsync();
            if (version != _statusRequest) return;
            if (status.Error is not null) throw new InvalidOperationException();
            ShowBlocked(new(status.BlockedLocalOperations?.Select(row =>
                new BlockedOperationItem(row.OperationId, row.RelativePath, row.Reason.ToString())).ToArray() ?? [],
                status.BlockedOperationCount ?? status.BlockedLocalOperations?.Count ?? 0,
                status.BlockedOperationCursor));
            PendingUploadsText.Text = AppLanguage.Text.FormatCount("Sync.UploadCount", status.PendingUploads);
            PendingConflictsText.Text = AppLanguage.Format("Sync.ConflictCount", status.PendingRemoteConflicts, status.PendingUploadConflicts);
            int offline = status.Instances.Count(instance => !instance.Enabled);
            OfflineNotice.IsOpen = offline > 0;
            OfflineNotice.Message = offline == 0 ? string.Empty : AppLanguage.Format("Sync.OfflineCount", offline);
            InstanceStatusList.ItemsSource = status.Instances.Select(instance =>
            {
                var text = AppLanguage.Text;
                string deployment = instance.Deployment is { } state
                    ? ControlMessageText.FormatDeployment(instance.DisplayName, state, text)
                    : $"{instance.DisplayName} · {text.LeftToRight(instance.Phase)}";
                var lines = new List<string> { deployment };
                string? fingerprint = instance.CursorFingerprint;
                if (instance.LastErrorCode is { } error)
                    lines.Add(text.Format("Sync.LastError", text.LeftToRight(error)));
                if (instance.TransferProgress is { } transfer)
                {
                    string operation = text.LeftToRight(transfer.Operation);
                    lines.Add(transfer.TotalBytes is { } total
                        ? text.Format("Sync.BytesTotal", operation, transfer.BytesTransferred, total)
                        : text.Format("Sync.BytesTransferred", operation, transfer.BytesTransferred));
                }
                if (instance.HealthIssues is { Count: > 0 } issues)
                    lines.AddRange(issues.Select(AdapterHealthText.Describe));
                foreach (var poll in instance.RemotePolling ?? [])
                {
                    string phase = text.Strings.GetValueOrDefault("Sync.Poll." + poll.Phase) ?? text.LeftToRight(poll.Phase);
                    if (poll.Reason is { } reason) phase += $" ({text.LeftToRight(reason)})";
                    lines.Add(text.Format("Sync.RemoteScan", phase));
                    if (poll.NextAttemptAt is { } retry) lines.Add(text.Format("Sync.NextAttempt", retry.ToLocalTime()));
                }
                lines.Add(fingerprint is null ? text.Get("Sync.NoCursor") :
                    instance.CursorUpdatedAt is { } updated ? text.Format("Sync.CursorDated", updated.ToLocalTime()) :
                    text.Get("Sync.Cursor"));
                return new SyncInstanceDisplay(string.Join(" · ", lines), fingerprint);
            }).ToArray();
            StatusMessageText.Text = status.BackgroundFailures is { Count: > 0 } errors
                ? AppLanguage.Format("Sync.BackgroundAttention", string.Join(", ", errors.Select(AppLanguage.Text.LeftToRight)))
                : status.Instances.Count == 0
                ? AppLanguage.Get("Sync.NoDeployments")
                : AppLanguage.Get("Sync.FingerprintNote");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (version == _statusRequest) StatusMessageText.Text = AppLanguage.Get("Sync.ReadFailed");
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

}

internal sealed record SyncInstanceDisplay(string Summary, string? Fingerprint)
{
    public Visibility FingerprintVisibility => Fingerprint is null ? Visibility.Collapsed : Visibility.Visible;
}
