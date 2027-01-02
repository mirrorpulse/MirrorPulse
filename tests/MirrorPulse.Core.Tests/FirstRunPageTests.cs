using System.Text.RegularExpressions;
using System.Xml.Linq;
using MirrorPulse.Core.Localization;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class FirstRunPageTests
{
    [TestMethod]
    [DataRow("Website", "https://mirrorpulse.github.io/")]
    [DataRow("Source", "https://github.com/mirrorpulse/MirrorPulse")]
    [DataRow("Issues", "https://github.com/mirrorpulse/MirrorPulse/issues")]
    [DataRow("Notice", "https://github.com/mirrorpulse/MirrorPulse/blob/main/NOTICE")]
    [DataRow("License", "https://github.com/mirrorpulse/MirrorPulse/blob/main/LICENSE")]
    public void AboutLinksIdentifyTheUpstreamProject(string key, string url)
    {
        var about = XDocument.Load(Path.Combine(TestRepository.FindRepositoryRoot(), "src", "MirrorPulse.App", "AboutPage.xaml"));
        var link = about.Descendants().Single(element => element.Name.LocalName == "HyperlinkButton"
            && (string?)element.Attribute("AutomationProperties.AutomationId") == "About" + key);
        Assert.AreEqual(url, (string?)link.Attribute("NavigateUri"));
        StringAssert.Contains((string?)link.Attribute("Content") ?? string.Empty, "About." + key);
    }

    [TestMethod]
    public void HomeOffersSetupAndAboutExplainsPrivacyWithoutAStartupNotice()
    {
        var path = Path.Combine(TestRepository.FindRepositoryRoot(), "src", "MirrorPulse.App", "MainPage.xaml");
        var content = File.ReadAllText(path);

        StringAssert.Contains(content, "x:Name=\"Welcome\"");
        var code = File.ReadAllText(path + ".cs");
        StringAssert.Contains(code, "Welcome.Text = AppLanguage.Format(\"QuickStart.Welcome\", ProductInfo.Name)");
        StringAssert.Contains(code, "typeof(QuickStartPage)");
        var about = XDocument.Load(Path.Combine(Path.GetDirectoryName(path)!, "AboutPage.xaml"));
        foreach (string key in new[] { "Privacy.LocalOnly", "Home.PrivacyDetail" })
        {
            Assert.IsFalse(content.Contains(key, StringComparison.Ordinal));
            var label = about.Descendants().Single(element => element.Name.LocalName == "TextBlock"
                && ((string?)element.Attribute("Text"))?.Contains(key, StringComparison.Ordinal) == true);
            Assert.IsFalse(label.Ancestors().Any(parent => parent.Name.LocalName is "InfoBar" or "Expander"));
        }
        StringAssert.Contains(content, "GetStartedButton");
        StringAssert.Contains(content, "GetStartedButton_Click");
    }

    [TestMethod]
    public void ConflictToastOpensOnlyItsOwnIdAndDisplaysTheLocalizedPathAsText()
    {
        const string path = "Docs/été & تقرير {1} %ProductName%.txt";
        Guid id = Guid.NewGuid();
        foreach (var locale in ProductText.Languages)
        {
            var text = ProductText.Select(locale.Value, []);
            var toast = XElement.Parse(MirrorPulse.Host.ConflictToast.Render(id, path, text));
            var action = toast.Descendants("action").Single();
            string target = (string)toast.Attribute("launch")!;
            Assert.IsTrue(Conflicts.ConflictNavigation.TryRead(new Uri(target), out var actual));
            Assert.AreEqual(id, actual);
            Assert.AreEqual(target, (string?)action.Attribute("arguments"));
            Assert.AreEqual("protocol", (string?)action.Attribute("activationType"));
            Assert.AreEqual("protocol", (string?)toast.Attribute("activationType"));
            Assert.AreEqual(text.Get("Notice.Open"), (string?)action.Attribute("content"));
            var lines = toast.Descendants("text").ToArray();
            Assert.HasCount(2, lines);
            Assert.IsTrue(lines.All(line => (string?)line.Attribute("lang") == locale.Value));
            Assert.AreEqual(text.Get("Notice.Title"), lines[0].Value);
            Assert.AreEqual(text.Format("Notice.Body", text.LeftToRight(path)), lines[1].Value);
        }
    }

    [TestMethod]
    public void EditionNamesAreLiteralAndNeverRewriteUserLabels()
    {
        foreach (var locale in ProductText.Languages)
        {
            var text = ProductText.Select(locale.Value, []);
            const string name = "Sample {1} Drive";
            const string label = "My %ProductName% {0}";
            string folder = text.Render(text.Strings["Form.FolderName"], name, [label]);
            StringAssert.Contains(folder, text.LeftToRight(name));
            StringAssert.Contains(folder, label);
            Assert.AreEqual(text.LeftToRight(ProductInfo.Name), text.Get("App.DisplayName"));
            Assert.AreEqual(text.Get("ConflictReason.ConflictOriginalUnavailable"),
                MirrorPulse.Control.Contracts.ConflictChoiceText.Explain("ConflictOriginalUnavailable", text));
            foreach (var entry in text.Strings)
            {
                Assert.IsFalse(entry.Value.Contains("MirrorPulse", StringComparison.Ordinal), entry.Key);
                Assert.IsFalse(text.Get(entry.Key).Contains("%ProductName%", StringComparison.Ordinal), entry.Key);
            }
        }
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
            string edition = text.LeftToRight("Sample Drive");
            foreach (string key in new[] { "QuickStart.Welcome", "QuickStart.DataFlow", "Market.Description", "Error.Platform" })
            {
                string message = text.Format(key, edition);
                StringAssert.Contains(message, edition);
                Assert.IsFalse(message.Contains("MirrorPulse", StringComparison.Ordinal), $"{locale} {key}");
            }
            Assert.IsTrue(PseudoLocalizationValidator.Validate(text.Strings).IsValid, locale.Value);
            CollectionAssert.AreEquivalent(english.Keys.ToArray(), text.Strings.Keys.ToArray());
            foreach (var entry in english)
            {
                string translated = text.Strings[entry.Key];
                Assert.IsFalse(string.IsNullOrWhiteSpace(translated), $"{locale} {entry.Key}");
                _ = System.Text.CompositeFormat.Parse(translated);
                CollectionAssert.AreEquivalent(Parameters(translated), Parameters(PseudoLocalizationValidator.Expand(translated)));
                CollectionAssert.AreEquivalent(Parameters(entry.Value), Parameters(translated), $"{locale} {entry.Key}");
                bool sharedSpelling = (locale.Value, entry.Key) is
                    ("fr-FR", "Release.Version" or "Conflict.Action") or ("es-ES", "Conflict.Side.Local" or "Cli.No");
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
    public void UploadCountersPreserveIntegerFormsAndLocalizedNumbers()
    {
        foreach (var locale in ProductText.Languages)
        {
            var text = ProductText.Select(locale.Value, []);
            foreach (string form in new[] { "Zero", "One", "Two", "Few", "Many", "Other" })
                Assert.IsTrue(text.Strings.ContainsKey($"Sync.UploadCount.{form}"));
            foreach (int count in new[] { 1, 2, 3, 10, 11, 12, 14, 21, 22, 99, 100, 101, 102, 103, 111, 12345, 1000000 })
                StringAssert.Contains(text.FormatCount("Sync.UploadCount", count), count.ToString("N0", text.Culture));
            Assert.AreEqual(text.Strings["Sync.UploadCount.Zero"], text.FormatCount("Sync.UploadCount", 0));
        }
        var ru = ProductText.Select("ru-RU", []);
        var ar = ProductText.Select("ar-SA", []);
        StringAssert.Contains(ru.FormatCount("Sync.UploadCount", 21), "локальная операция ");
        StringAssert.Contains(ru.FormatCount("Sync.UploadCount", 22), "локальные операции ");
        StringAssert.Contains(ru.FormatCount("Sync.UploadCount", 112), "локальных операций ");
        StringAssert.Contains(ar.FormatCount("Sync.UploadCount", 2), "عمليتان محليتان");
        StringAssert.Contains(ar.FormatCount("Sync.UploadCount", 103), "عمليات محلية");
        StringAssert.Contains(ar.FormatCount("Sync.UploadCount", 11), "عملية محلية");
        Assert.Throws<ArgumentOutOfRangeException>(() => ar.FormatCount("Sync.UploadCount", -1));
    }

    [TestMethod]
    public void PackagedPagesOnlyUseDeclaredLocalizedTextKeys()
    {
        var resources = ProductText.Select("en-US", []).Strings.Keys.ToHashSet(StringComparer.Ordinal);
        string pages = Path.Combine(TestRepository.FindRepositoryRoot(), "src", "MirrorPulse.App");
        int bindings = 0;
        foreach (string path in Directory.GetFiles(pages, "*.cs"))
        {
            Assert.IsFalse(Regex.IsMatch(File.ReadAllText(path),
                """\b(?:Text|Content|Header|Title|Description|PlaceholderText|Message)\s*=\s*\$?"\p{L}"""),
                $"Unlocalized display assignment in {Path.GetFileName(path)}");
        }
        foreach (string path in Directory.GetFiles(pages, "*.xaml"))
        {
            string markup = File.ReadAllText(path);
            foreach (var attribute in XDocument.Parse(markup).Descendants().Attributes())
            {
                if (attribute.Name.LocalName is not ("Text" or "Content" or "Title" or "Header" or "PlaceholderText" or
                    "AutomationProperties.Name" or "Description" or "PrimaryButtonText" or "CloseButtonText")) continue;
                string literal = attribute.Value.Trim();
                if (literal.StartsWith('{') || !literal.Any(char.IsLetter)) continue;
                Assert.IsTrue((Path.GetFileName(path), attribute.Name.LocalName, literal) is
                    ("AboutPage.xaml", "Text", "MirrorPulse Team") or
                    ("MainWindow.xaml", "Title", "MirrorPulse.App") or
                    ("AdapterInstallPage.xaml", "PlaceholderText", @"C:\Path\to\Adapter.mpadapter"),
                    $"Unlocalized {attribute.Name} in {Path.GetFileName(path)}");
            }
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
