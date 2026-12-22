using System.Text.RegularExpressions;
using MirrorPulse.Core.Localization;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class FirstRunPageTests
{
    [TestMethod]
    public void FirstRunPageProvidesWelcomePrivacyAndGetStartedControls()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/MirrorPulse.App/MainPage.xaml"));
        var content = File.ReadAllText(path);

        StringAssert.Contains(content, "x:Name=\"Welcome\"");
        var code = File.ReadAllText(path + ".cs");
        StringAssert.Contains(code, "Welcome.Text = AppLanguage.Format(\"QuickStart.Welcome\", ProductInfo.Name)");
        StringAssert.Contains(code, "typeof(QuickStartPage)");
        StringAssert.Contains(content, "Privacy.LocalOnly");
        StringAssert.Contains(content, "GetStartedButton");
        StringAssert.Contains(content, "GetStartedButton_Click");
    }

    [TestMethod]
    public void SixEmbeddedLanguagesPreservePlaceholdersAndReadLocalizationsWithoutFallback()
    {
        var english = ProductText.Select("en-US", []).Strings;
        var identicalAllowed = new HashSet<string>(StringComparer.Ordinal) { "App.DisplayName" };
        Assert.AreEqual(6, ProductText.Languages.Count);
        foreach (var locale in ProductText.Languages)
        {
            var text = ProductText.Select(locale.Value, []);
            Assert.AreEqual(locale, text.Locale);
            CollectionAssert.AreEquivalent(english.Keys.ToArray(), text.Strings.Keys.ToArray());
            foreach (var entry in english)
            {
                string translated = text.Strings[entry.Key];
                Assert.IsFalse(string.IsNullOrWhiteSpace(translated), $"{locale} {entry.Key}");
                CollectionAssert.AreEquivalent(Parameters(entry.Value), Parameters(translated), $"{locale} {entry.Key}");
                bool sharedSpelling = (locale.Value, entry.Key) is
                    ("fr-FR", "Store.Version" or "Conflict.Action") or ("es-ES", "Conflict.Side.Local" or "Cli.No");
                if (locale.Value != "en-US" && !identicalAllowed.Contains(entry.Key) && !sharedSpelling)
                    Assert.AreNotEqual(entry.Value, translated, $"{locale} {entry.Key}");
            }
        }

        var arabic = ProductText.Select(null, ["de-DE", "ar-EG", "en-US"]);
        Assert.AreEqual("ar-SA", arabic.Locale.Value);
        Assert.IsTrue(arabic.IsRightToLeft);
        Assert.AreEqual("\u2066C:\\Example\u2069", arabic.LeftToRight("C:\\Example"));
        Assert.AreEqual("fr-FR", ProductText.Select("fr-CA", ["ar-SA"]).Locale.Value);
        Assert.AreEqual("en-US", ProductText.Select(null, ["de-DE"]).Locale.Value);
    }

    private static string[] Parameters(string message) => Regex.Matches(message, @"\{\d+(?=[:}])")
        .Select(match => match.Value).ToArray();

    [TestMethod]
    public void PackagedPagesOnlyUseDeclaredLocalizedTextKeys()
    {
        var resources = ProductText.Select("en-US", []).Strings.Keys.ToHashSet(StringComparer.Ordinal);
        string pages = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/MirrorPulse.App"));
        int bindings = 0;
        foreach (string path in Directory.GetFiles(pages, "*.xaml"))
        {
            string markup = File.ReadAllText(path);
            Assert.IsFalse(Regex.IsMatch(markup, @"\{StaticResource [\w]+\.[\w.]+\}"),
                $"{Path.GetFileName(path)} expects dynamic product text in the XAML resource dictionary.");
            foreach (Match resource in Regex.Matches(markup, @"\{x:Bind\s+text:AppLanguage\.Get\('([\w.]+)'\)"))
            {
                Assert.Contains(resource.Groups[1].Value, resources, $"{Path.GetFileName(path)} uses an undeclared text key.");
                bindings++;
            }
        }
        Assert.IsGreaterThan(0, bindings);
    }
}
