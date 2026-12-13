using Microsoft.UI.Xaml.Controls;
using MirrorPulse.Core;

namespace MirrorPulse.App;

public sealed class AboutPage : Page
{
    public AboutPage()
    {
        Content = new StackPanel
        {
            Spacing = 16,
            Padding = new Microsoft.UI.Xaml.Thickness(32),
            Children =
            {
                new TextBlock { Text = ProductInfo.Name, FontSize = 28 },
                new TextBlock { Text = typeof(App).Assembly.GetName().Version?.ToString(3) ?? string.Empty },
                new TextBlock { Text = "MirrorPulse Team" },
            }
        };
    }
}
