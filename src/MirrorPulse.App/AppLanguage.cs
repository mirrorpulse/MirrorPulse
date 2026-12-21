using MirrorPulse.Core.Localization;
using Windows.System.UserProfile;

namespace MirrorPulse.App;

internal static class AppLanguage
{
    private const string SettingName = "DisplayLanguage";
    internal static ProductText Text { get; } = ProductText.Select(Preference, GlobalizationPreferences.Languages);

    internal static string? Preference => ClientPreferences.Read(SettingName);

    internal static void SetPreference(string? culture) => ClientPreferences.Write(SettingName, culture);

    internal static string Get(string key) => Text.Get(key);
    internal static string Format(string key, params object[] arguments) => Text.Format(key, arguments);
}

internal static class ClientPreferences
{
    internal static string? Read(string key)
    {
        try { return Windows.Storage.ApplicationData.Current.LocalSettings.Values[key] as string; }
        catch (Exception error) when (error is KeyNotFoundException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    internal static void Write(string key, string? value)
    {
        var values = Windows.Storage.ApplicationData.Current.LocalSettings.Values;
        if (value is null) values.Remove(key);
        else values[key] = value;
    }
}
