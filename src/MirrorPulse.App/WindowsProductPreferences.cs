using MirrorPulse.Core.Localization;
using Microsoft.Win32;
using MirrorPulse.Core;
using Windows.System.UserProfile;

namespace MirrorPulse.App;

// Only presentation preferences are shared with the notification publisher.
internal static class WindowsProductPreferences
{
    internal static ProductText SelectLanguage() =>
        ProductText.Select(Read(ProductText.DisplayLanguagePreference), GlobalizationPreferences.Languages);

    internal static string? Read(string key)
    {
        try
        {
            using var preferences = Registry.CurrentUser.OpenSubKey(ProductInfo.Edition.UserRegistryKey);
            return preferences?.GetValue(key) as string;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    internal static void Write(string key, string? value)
    {
        try
        {
            using var preferences = Registry.CurrentUser.CreateSubKey(ProductInfo.Edition.UserRegistryKey);
            if (value is null) preferences.DeleteValue(key, throwOnMissingValue: false);
            else preferences.SetValue(key, value, RegistryValueKind.String);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new InvalidOperationException("Cannot save desktop preferences.", error);
        }
    }
}
