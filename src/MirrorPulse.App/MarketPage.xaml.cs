using Microsoft.UI.Xaml.Controls;
using MirrorPulse.Core;

namespace MirrorPulse.App;

public sealed class MarketPage : Page
{
    public MarketPage()
    {
        Content = new StackPanel
        {
            Spacing = 16,
            Padding = new Microsoft.UI.Xaml.Thickness(32),
            Children =
            {
                new TextBlock { Text = "Market", FontSize = 28 },
                new TextBlock { Text = "Coming soon" },
            }
        };
    }
}
