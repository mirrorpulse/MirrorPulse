using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using MirrorPulse.Core;

namespace MirrorPulse.App;

public sealed class AboutPage : Page
{
    public AboutPage()
    {
        var name = new TextBlock { Text = ProductInfo.Name, FontSize = 28, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(name, "AboutProduct");
        var team = new TextBlock { Text = "MirrorPulse Team" };
        AutomationProperties.SetAutomationId(team, "AboutTeam");
        var details = new StackPanel
        {
            Spacing = 12,
            Padding = new Thickness(32),
            Children =
            {
                name,
                new TextBlock { Text = $"Version {typeof(App).Assembly.GetName().Version?.ToString(3)}", IsTextSelectionEnabled = true },
                team
            }
        };
        try
        {
            var package = Windows.ApplicationModel.Package.Current.Id;
            var version = package.Version;
            var identity = new TextBlock
            {
                Text = $"{package.Name}  ·  {version.Major}.{version.Minor}.{version.Build}.{version.Revision}",
                IsTextSelectionEnabled = true,
                TextWrapping = TextWrapping.Wrap
            };
            AutomationProperties.SetAutomationId(identity, "AboutPackage");
            details.Children.Add(identity);
        }
        catch (InvalidOperationException) { }
        catch (System.Runtime.InteropServices.COMException error) when (error.HResult == unchecked((int)0x80073D54)) { }
        Content = new ScrollViewer { Content = details };
    }
}
