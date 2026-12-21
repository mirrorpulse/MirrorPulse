using MirrorPulse.Core.Localization;

namespace MirrorPulse.App;

internal static class AppLanguage
{
    internal static ProductText Text { get; } = WindowsProductPreferences.SelectLanguage();

    internal static string? Preference => WindowsProductPreferences.Read(ProductText.DisplayLanguagePreference);

    internal static void SetPreference(string? culture) => WindowsProductPreferences.Write(ProductText.DisplayLanguagePreference, culture);

    internal static string Get(string key) => Text.Get(key);
    internal static string Format(string key, params object[] arguments) => Text.Format(key, arguments);
}
