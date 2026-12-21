using MirrorPulse.Core.Localization;
using Windows.Storage;
using Windows.System.UserProfile;

namespace MirrorPulse.App;

// Packaged desktop processes share only the current edition's Windows local settings.
internal static class WindowsProductPreferences
{
    internal static ProductText SelectLanguage() =>
        ProductText.Select(Read(ProductText.DisplayLanguagePreference), GlobalizationPreferences.Languages);

    internal static string? Read(string key)
    {
        try
        {
            return ApplicationData.Current.LocalSettings.Values.TryGetValue(key, out var value) ? value as string : null;
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    internal static void Write(string key, string? value)
    {
        var values = ApplicationData.Current.LocalSettings.Values;
        if (value is null) values.Remove(key);
        else values[key] = value;
    }
}
