using System.Collections.Concurrent;
using System.Globalization;
using System.Xml.Linq;
using MirrorPulse.Core.Contracts;

namespace MirrorPulse.Core.Localization;

public sealed class ProductText
{
    public const string DisplayLanguagePreference = "DisplayLanguage";

    private static readonly LocaleCode[] Supported = new[] { "en-US", "zh-CN", "ar-SA", "fr-FR", "ru-RU", "es-ES" }
        .Select(LocaleCode.Parse).ToArray();
    private static readonly ConcurrentDictionary<LocaleCode, IReadOnlyDictionary<string, string>> Catalogs = new();

    private ProductText(LocaleCode locale)
    {
        Locale = locale;
        Culture = CultureInfo.GetCultureInfo(locale.Value);
    }

    public static IReadOnlyList<LocaleCode> Languages { get; } = Array.AsReadOnly(Supported);
    public LocaleCode Locale { get; }
    public CultureInfo Culture { get; }
    public bool IsRightToLeft => Culture.TextInfo.IsRightToLeft;
    public IReadOnlyDictionary<string, string> Strings => Catalogs.GetOrAdd(Locale, Load);

    public static ProductText Select(string? preferred, IEnumerable<string> systemLanguages)
    {
        if (LocaleCode.TryParse(preferred, out var explicitLocale))
        {
            var match = LocaleFallbackResolver.Resolve(explicitLocale, Supported, LocaleCode.EnglishUnitedStates);
            if (match != LocaleCode.EnglishUnitedStates || explicitLocale.Value.Split('-')[0] == "en")
                return new(match);
        }

        foreach (string language in systemLanguages)
        {
            if (!LocaleCode.TryParse(language, out var systemLocale)) continue;
            var match = LocaleFallbackResolver.Resolve(systemLocale, Supported, LocaleCode.EnglishUnitedStates);
            if (match != LocaleCode.EnglishUnitedStates || systemLocale.Value.Split('-')[0] == "en")
                return new(match);
        }
        return new(LocaleCode.EnglishUnitedStates);
    }

    private string Template(string key) => Strings.TryGetValue(key, out var value) ? value :
        Catalogs.GetOrAdd(LocaleCode.EnglishUnitedStates, Load)[key];

    public string Get(string key) => Render(Template(key), ProductInfo.Name, null);

    public string Format(string key, params object[] arguments) => Render(Template(key), ProductInfo.Name, arguments);

    internal string Render(string template, string productName, object[]? arguments)
    {
        // Expand only resource text. Names may contain braces and user labels may contain the token.
        const string token = "%ProductName%";
        if (template.Contains(token, StringComparison.Ordinal))
        {
            string name = LeftToRight(productName);
            if (arguments is not null) name = name.Replace("{", "{{").Replace("}", "}}");
            template = template.Replace(token, name, StringComparison.Ordinal);
        }
        return arguments is null ? template : string.Format(Culture, template, arguments);
    }

    // Integer cardinal forms for product counters. Zero always has its own empty-state message.
    public string FormatCount(string key, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        int last = count % 10, pair = count % 100;
        string form = (Locale.Value, count) switch
        {
            (_, 0) => "Zero",
            ("zh-CN", _) => "Other",
            (_, 1) => "One",
            ("ar-SA", 2) => "Two",
            ("ar-SA", _) when pair is >= 3 and <= 10 => "Few",
            ("ar-SA", _) when pair >= 11 => "Many",
            ("ru-RU", _) when last == 1 && pair != 11 => "One",
            ("ru-RU", _) when last is >= 2 and <= 4 && pair is not (>= 12 and <= 14) => "Few",
            ("ru-RU", _) => "Many",
            ("fr-FR" or "es-ES", _) when count % 1_000_000 == 0 => "Many",
            _ => "Other",
        };
        return string.Format(Culture, Strings[$"{key}.{form}"], count);
    }

    // The caller can put a selectable path or command in its own LTR control. When
    // embedding machine data in a sentence, directional isolates keep its order.
    public string LeftToRight(string value) => IsRightToLeft ? "\u2066" + value + "\u2069" : value;

    private static IReadOnlyDictionary<string, string> Load(LocaleCode locale)
    {
        var assembly = typeof(ProductText).Assembly;
        string wanted = $"MirrorPulse.Text/{locale.Value}/Resources.resw";
        string name = assembly.GetManifestResourceNames().Single(item =>
            item.Replace('\\', '/') == wanted);
        using var stream = assembly.GetManifestResourceStream(name)!;
        var strings = XDocument.Load(stream).Root!.Elements("data")
            .ToDictionary(data => (string)data.Attribute("name")!, data => data.Element("value")!.Value, StringComparer.Ordinal);
        return new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(strings);
    }
}
