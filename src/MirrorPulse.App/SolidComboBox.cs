using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace MirrorPulse.App;

/// <summary>Keep the detached popup opaque even when the system acrylic backdrop is unavailable.</summary>
public sealed class SolidComboBox : ComboBox
{
    public SolidComboBox()
    {
        DropDownOpened += (_, _) => UpdateSurface();
        ActualThemeChanged += (_, _) => UpdateSurface();
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        UpdateSurface();
    }

    private void UpdateSurface()
    {
        if (GetTemplateChild("PopupBorder") is not Border surface) return;
        var color = new AccessibilitySettings().HighContrast
            ? new UISettings().GetColorValue(UIColorType.Background)
            : ActualTheme == ElementTheme.Dark
                ? Windows.UI.Color.FromArgb(255, 44, 44, 44)
                : Windows.UI.Color.FromArgb(255, 249, 249, 249);
        surface.Background = new SolidColorBrush(color);
    }
}
