using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace MirrorPulse.App;

/// <summary>Keep related commands in reading order and wrap at their localized widths.</summary>
public sealed partial class ActionRow : Panel
{
    private const double Gap = 8;

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (UIElement child in Children)
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        return LayoutRows(availableSize.Width, arrange: false);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        LayoutRows(finalSize.Width, arrange: true);
        return finalSize;
    }

    private Size LayoutRows(double width, bool arrange)
    {
        double x = 0, y = 0, height = 0, used = 0;
        foreach (UIElement child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            Size size = child.DesiredSize;
            if (x > 0 && x + Gap + size.Width > width)
            {
                y += height + Gap;
                x = height = 0;
            }
            if (x > 0) x += Gap;
            if (arrange) child.Arrange(new Rect(x, y, size.Width, size.Height));
            x += size.Width;
            used = Math.Max(used, x);
            height = Math.Max(height, size.Height);
        }
        return new Size(used, y + height);
    }
}
