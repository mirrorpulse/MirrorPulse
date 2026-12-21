using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MirrorPulse.Control.Client;
using MirrorPulse.Core;
using MirrorPulse.Core.Contracts;
using Windows.Storage;
using Windows.System;

namespace MirrorPulse.App;

internal sealed record FirstDeployment(string InstallId);

public sealed partial class QuickStartPage : Page
{
    private const string DismissedSetting = "QuickStartDismissed";
    private static bool _dismissedForSession;
    private readonly DispatcherTimer _firstScan = new() { Interval = TimeSpan.FromSeconds(2) };
    private CancellationTokenSource? _request;
    private string? _instanceId;
    private string? _folder;

    public QuickStartPage()
    {
        InitializeComponent();
        TitleText.Text = AppLanguage.Format("QuickStart.Welcome", ProductInfo.Name);
        _firstScan.Tick += async (_, _) => await ReadAsync(reconnect: false);
        Loaded += async (_, _) => await ReadAsync(reconnect: false);
        Unloaded += (_, _) =>
        {
            _firstScan.Stop();
            _request?.Cancel();
        };
    }

    internal static bool ShouldOffer => !_dismissedForSession && WindowsProductPreferences.Read(DismissedSetting) is null;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _instanceId = e.Parameter is InstanceId instance ? instance.ToString() : null;
    }

    private async Task ReadAsync(bool reconnect)
    {
        if (_request is not null) return;
        _firstScan.Stop();
        using var request = new CancellationTokenSource();
        _request = request;
        Refresh.IsEnabled = Continue.IsEnabled = OpenFolder.IsEnabled = false;
        Status.Message = AppLanguage.Get("QuickStart.Checking");
        Status.Severity = InfoBarSeverity.Informational;
        _folder = null;
        try
        {
            if (reconnect) await AppControl.EnsureReadyAsync(request.Token);
            var topology = await AppControl.Client.GetAdapterTopologyAsync(request.Token);
            var settings = await AppControl.Client.GetSettingsAsync(request.Token);
            if (request.IsCancellationRequested) return;
            string syncRoot = settings.SyncRootPath ?? throw new InvalidDataException();
            LocationText.Text = syncRoot;
            var instance = topology.Instances.FirstOrDefault(item => item.InstanceId == _instanceId) ??
                topology.Instances.OrderBy(item => item.CreatedAt).FirstOrDefault();
            Choices.Visibility = instance is null ? Visibility.Visible : Visibility.Collapsed;
            SyncActions.Visibility = instance is null ? Visibility.Collapsed : Visibility.Visible;
            if (instance is null)
            {
                var direct = ProductInfo.Edition.DirectAdapterId?.Value;
                Sources.ItemsSource = topology.Installations
                    .Where(item => item.IsSigned && item.Form is not null &&
                        (direct is null || item.AdapterId == direct))
                    .GroupBy(item => item.AdapterId, StringComparer.Ordinal)
                    .Select(group => group.OrderByDescending(item => AdapterPackageVersion.Parse(item.Version)).First())
                    .Select(item => (Installation: item, Title: item.Form!.Presentation?.Title ?? item.Form.Title))
                    .OrderBy(item => item.Title, StringComparer.Create(AppLanguage.Text.Culture, ignoreCase: true))
                    .Select(item =>
                    {
                        var choice = new ComboBoxItem { Content = item.Title, Tag = item.Installation.InstallId };
                        AutomationProperties.SetAutomationId(choice, "SetupAdapter." + item.Installation.AdapterId);
                        return choice;
                    })
                    .ToArray();
                Sources.SelectedIndex = Sources.Items.Count == 0 ? -1 : 0;
                Continue.IsEnabled = Sources.SelectedIndex >= 0;
                Status.Message = AppLanguage.Get(Continue.IsEnabled ? "QuickStart.PickSource" : "QuickStart.NoSource");
                return;
            }

            Later.Content = AppLanguage.Get("QuickStart.Done");
            var roots = await AppControl.Client.GetRootsAsync(request.Token);
            var root = roots.SingleOrDefault(item => item.Root.InstanceId == instance.InstanceId);
            var status = await AppControl.Client.GetStatusAsync(request.Token);
            if (request.IsCancellationRequested) return;
            var live = status.Instances.SingleOrDefault(item => item.InstanceId == instance.InstanceId);
            if (root is not null)
                LocationText.Text = Path.Combine(syncRoot, root.Root.DirectoryName);

            bool ready = root?.NamespaceReady == true && live?.WorkerConnected == true &&
                live.RemotePolling?.Any(item => item.RootId == root.Root.RootId && item.LastSuccessfulScan.HasValue) == true;
            if (ready)
            {
                _folder = LocationText.Text;
                OpenFolder.IsEnabled = true;
                Status.Severity = InfoBarSeverity.Success;
                Status.Message = AppLanguage.Get("QuickStart.Ready");
            }
            else
            {
                string waitMessage = root?.NamespaceRecoveryCode is not null ? "QuickStart.Review" :
                    !instance.Enabled ? "QuickStart.Disabled" : live?.HealthIssues?.Count > 0 ?
                    "QuickStart.CheckSettings" : "QuickStart.SyncPending";
                Status.Message = AppLanguage.Get(waitMessage);
                if (waitMessage == "QuickStart.SyncPending") _firstScan.Start();
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (MirrorPulseControlException failure)
        {
            Status.Severity = InfoBarSeverity.Warning;
            Status.Message = AppLanguage.Get(failure.Error.Code.StartsWith("mp.catalog.", StringComparison.Ordinal)
                ? "QuickStart.Review" : "QuickStart.Retry");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Status.Severity = InfoBarSeverity.Warning;
            Status.Message = AppLanguage.Get("QuickStart.Retry");
        }
        finally
        {
            _request = null;
            Refresh.IsEnabled = true;
        }
    }

    private void Configure_Click(object sender, RoutedEventArgs args)
    {
        if (Sources.SelectedItem is ComboBoxItem { Tag: string installId })
            Frame.Navigate(typeof(InstanceConfigurationPage), new FirstDeployment(installId));
    }

    private async void Refresh_Click(object sender, RoutedEventArgs args) => await ReadAsync(reconnect: true);

    private async void OpenFolder_Click(object sender, RoutedEventArgs args)
    {
        if (_folder is not { } path) return;
        try
        {
            if (!await Launcher.LaunchFolderAsync(await StorageFolder.GetFolderFromPathAsync(path)))
                Status.Message = AppLanguage.Get("QuickStart.ExplorerFailed");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Status.Message = AppLanguage.Get("QuickStart.ExplorerFailed");
        }
    }

    private void Later_Click(object sender, RoutedEventArgs args)
    {
        _dismissedForSession = true;
        try { WindowsProductPreferences.Write(DismissedSetting, "1"); }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // An unpackaged development process may not have a Windows settings store.
        }
        ((App)Application.Current).CurrentWindow.NavigateHome();
    }
}
