using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using MirrorPulse.Core;

namespace MirrorPulse.App;

public sealed class MarketPage : Page
{
    public MarketPage()
    {
        var title = new TextBlock { Text = "Coming soon", FontSize = 24, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        AutomationProperties.SetAutomationId(title, "MarketPreview");
        var panel = new StackPanel
        {
            Padding = new Thickness(32),
            Spacing = 16,
            MaxWidth = 540,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        panel.Children.Add(new FontIcon { Glyph = "\uE719", FontSize = 56, HorizontalAlignment = HorizontalAlignment.Left });
        panel.Children.Add(title);
        panel.Children.Add(new TextBlock
        {
            Text = $"Market will help you discover Adapters for {ProductInfo.Name}.",
            TextWrapping = TextWrapping.Wrap
        });
        if (ProductInfo.Edition.DirectAdapterId is null)
        {
            var install = new Button { Content = "Install a signed package" };
            install.Click += (_, _) => Frame.Navigate(typeof(AdapterInstallPage));
            panel.Children.Add(install);
        }

        Content = new ScrollViewer { Content = panel };
    }
}
