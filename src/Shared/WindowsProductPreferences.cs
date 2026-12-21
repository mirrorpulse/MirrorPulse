using MirrorPulse.Core.Localization;
using Windows.Storage;
using Windows.System.UserProfile;

namespace MirrorPulse.Localization;

// Packaged desktop processes share only the current edition's Windows local settings.
internal static class WindowsProductPreferences
{
    internal const string DisplayLanguage = "DisplayLanguage";

    internal static ProductText SelectLanguage() => ProductText.Select(Read(DisplayLanguage), GlobalizationPreferences.Languages);

    internal static string? Read(string key)
    {
        try { return ApplicationData.Current.LocalSettings.Values[key] as string; }
        catch (Exception error) when (error is KeyNotFoundException or InvalidOperationException or System.Runtime.InteropServices.COMException)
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
