using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using MirrorPulse.Core;
using MirrorPulse.Core.Packaging;

namespace MirrorPulse.App;

public sealed partial class AboutPage : Page
{
    public AboutPage()
    {
        InitializeComponent();
        OptionalContent.Track(CheckResult, UpdateStatus);
        ProductTitle.Text = ProductInfo.Name;
        ProjectHeading.Text = AppLanguage.Format("About.Project", AppLanguage.Text.LeftToRight("MirrorPulse"));
        var version = typeof(App).Assembly.GetName().Version;
        AppVersion.Text = AppLanguage.Format("Release.Version", AppLanguage.Text.LeftToRight(ProductInfo.ReleaseVersion));
        PackageIdentity.Text = $"{ProductInfo.Edition.IdentityPrefix}  ·  {version}";
        CheckNow.IsEnabled = AutomaticChecks.IsEnabled = DesktopUpdates.Current.Releases is not null;
        try { AutomaticChecks.IsChecked = DesktopUpdatePreferences.Automatic; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AutomaticChecks.IsEnabled = false;
            CheckResult.Text = AppLanguage.Get("Release.PreferenceError");
        }
    }

    internal void SetHostPending(bool pending) => QuickStartButton.IsEnabled = !pending;

    private void QuickStart_Click(object sender, RoutedEventArgs args) => Frame.Navigate(typeof(QuickStartPage));

    private void AutomaticChecks_Click(object sender, RoutedEventArgs args)
    {
        try { DesktopUpdatePreferences.Automatic = AutomaticChecks.IsChecked == true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AutomaticChecks.IsChecked = AutomaticChecks.IsChecked != true;
            CheckResult.Text = AppLanguage.Get("Release.PreferenceError");
        }
    }

    private async void CheckNow_Click(object sender, RoutedEventArgs args)
    {
        CheckNow.IsEnabled = false;
        CheckResult.Text = AppLanguage.Get("Release.Checking");
        try
        {
            var result = await DesktopUpdates.Current.CheckAsync();
            ReleasePage.NavigateUri = result.ReleasePage ?? DesktopUpdates.Current.Releases;
            ReleasePage.Visibility = Visibility.Visible;
            CheckResult.Text = result.Version is { } version
                ? AppLanguage.Format("Release.Available", AppLanguage.Text.LeftToRight(version))
                : AppLanguage.Get("Release." + result.State);
            LiveRegion.Announce(CheckResult);
        }
        finally { CheckNow.IsEnabled = true; }
    }

    private void ShowChannel_Click(object sender, RoutedEventArgs args)
    {
        var listing = DesktopUpdates.Current.Releases;
        string state = listing is null ? "Independent" : "GitHub";
        ReleasePage.Visibility = listing is null ? Visibility.Collapsed : Visibility.Visible;
        ReleasePage.NavigateUri = listing;
        UpdateStatus.Text = AppLanguage.Get("Release." + state);
        AutomationProperties.SetAutomationId(UpdateStatus, "ReleaseChannel." + state);
        AutomationProperties.SetName(UpdateStatus, UpdateStatus.Text);
        LiveRegion.Announce(UpdateStatus);
    }
}
