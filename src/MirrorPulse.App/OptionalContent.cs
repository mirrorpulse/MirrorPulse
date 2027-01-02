using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MirrorPulse.App;

/// <summary>Remove empty status rows and their StackPanel spacing until feedback is available.</summary>
internal static class OptionalContent
{
    internal static void Track(params FrameworkElement[] elements)
    {
        foreach (var element in elements)
        {
            var property = element switch
            {
                InfoBar => InfoBar.IsOpenProperty,
                TextBlock => TextBlock.TextProperty,
                _ => throw new ArgumentException("Expected a status message or notice.", nameof(elements)),
            };
            Update(element, property);
            element.RegisterPropertyChangedCallback(property, Update);
        }
    }

    private static void Update(DependencyObject sender, DependencyProperty property)
    {
        var element = (FrameworkElement)sender;
        bool visible = sender.GetValue(property) switch
        {
            string message => !string.IsNullOrWhiteSpace(message),
            true => true,
            _ => false,
        };
        element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }
}
