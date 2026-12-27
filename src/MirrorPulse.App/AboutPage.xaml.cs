using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using MirrorPulse.Core;

namespace MirrorPulse.App;

public sealed partial class AboutPage : Page
{
    public AboutPage()
    {
        InitializeComponent();
        ProductTitle.Text = ProductInfo.Name;
        var version = typeof(App).Assembly.GetName().Version;
        AppVersion.Text = AppLanguage.Format("Release.Version", AppLanguage.Text.LeftToRight(version?.ToString(3) ?? "—"));
        PackageIdentity.Text = $"{ProductInfo.Edition.IdentityPrefix}  ·  {version}";
    }

    private void ShowChannel_Click(object sender, RoutedEventArgs args)
    {
        var listing = DesktopReleaseChannel.ForEdition(ProductInfo.Edition.Id);
        string state = listing is null ? "Independent" : "GitHub";
        ReleasePage.Visibility = listing is null ? Visibility.Collapsed : Visibility.Visible;
        ReleasePage.NavigateUri = listing;
        UpdateStatus.Text = AppLanguage.Get("Release." + state);
        AutomationProperties.SetAutomationId(UpdateStatus, "ReleaseChannel." + state);
        AutomationProperties.SetName(UpdateStatus, UpdateStatus.Text);
        LiveRegion.Announce(UpdateStatus);
    }
}
