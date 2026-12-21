using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using MirrorPulse.Core;

namespace MirrorPulse.App;

public sealed partial class AboutPage : Page
{
    private CancellationTokenSource? _check;
    private Uri? _listing;

    public AboutPage()
    {
        InitializeComponent();
        ProductTitle.Text = ProductInfo.Name;
        AppVersion.Text = AppLanguage.Format("Store.Version",
            AppLanguage.Text.LeftToRight(typeof(App).Assembly.GetName().Version?.ToString(3) ?? "—"));
        try
        {
            var package = Windows.ApplicationModel.Package.Current.Id;
            var version = package.Version;
            PackageIdentity.Text = $"{package.Name}  ·  {version.Major}.{version.Minor}.{version.Build}.{version.Revision}";
        }
        catch (InvalidOperationException) { }
        catch (System.Runtime.InteropServices.COMException error) when (error.HResult == unchecked((int)0x80073D54)) { }
        Unloaded += (_, _) => _check?.Cancel();
    }

    private async void CheckForUpdates_Click(object sender, RoutedEventArgs args)
    {
        if (_check is not null) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var request = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, request.Token);
        _check = request;
        CheckForUpdates.IsEnabled = false;
        CancelCheck.Visibility = Visibility.Visible;
        OpenStore.Visibility = Visibility.Collapsed;
        _listing = null;
        UpdateStatus.Text = AppLanguage.Get("Store.Checking");
        AutomationProperties.SetAutomationId(UpdateStatus, "StoreUpdateState.Checking");
        try
        {
            var result = await StoreUpdateCheck.CheckAsync(linked.Token);
            UpdateStatus.Text = AppLanguage.Get("Store." + result.State);
            AutomationProperties.SetAutomationId(UpdateStatus, "StoreUpdateState." + result.State);
            _listing = result.Listing;
            OpenStore.Visibility = _listing is null ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (OperationCanceledException)
        {
            string state = request.IsCancellationRequested ? "Cancelled" : "Failed";
            UpdateStatus.Text = AppLanguage.Get("Store." + state);
            AutomationProperties.SetAutomationId(UpdateStatus, "StoreUpdateState." + state);
        }
        finally
        {
            _check = null;
            CancelCheck.Visibility = Visibility.Collapsed;
            CheckForUpdates.IsEnabled = true;
        }
    }

    private void CancelCheck_Click(object sender, RoutedEventArgs args) => _check?.Cancel();

    private async void OpenStore_Click(object sender, RoutedEventArgs args)
    {
        if (_listing is not { } listing) return;
        try
        {
            if (await Windows.System.Launcher.LaunchUriAsync(listing)) return;
        }
        catch (System.Runtime.InteropServices.COMException) { }
        UpdateStatus.Text = AppLanguage.Get("Store.StoreUnavailable");
    }
}
