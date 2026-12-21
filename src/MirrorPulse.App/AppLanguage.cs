using MirrorPulse.Core.Localization;
using MirrorPulse.Localization;

namespace MirrorPulse.App;

internal static class AppLanguage
{
    internal static ProductText Text { get; } = WindowsProductPreferences.SelectLanguage();

    internal static string? Preference => WindowsProductPreferences.Read(WindowsProductPreferences.DisplayLanguage);

    internal static void SetPreference(string? culture) => WindowsProductPreferences.Write(WindowsProductPreferences.DisplayLanguage, culture);

    internal static string Get(string key) => Text.Get(key);
    internal static string Format(string key, params object[] arguments) => Text.Format(key, arguments);
}
