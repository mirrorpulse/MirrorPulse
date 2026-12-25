using System.Xml.Linq;
using MirrorPulse.Core.Localization;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class SyncStatusPageTests
{
    [TestMethod]
    public void SyncStatusPageSurfacesOfflineAndTransferProgressState()
    {
        string repository = FindRepositoryRoot();
        string markup = File.ReadAllText(Path.Combine(repository, "src", "MirrorPulse.App", "SyncStatusPage.xaml"));
        string code = File.ReadAllText(Path.Combine(repository, "src", "MirrorPulse.App", "SyncStatusPage.xaml.cs"));

        StringAssert.Contains(markup, "OfflineNotice");
        StringAssert.Contains(code, "Sync.OfflineCount");
        StringAssert.Contains(ProductText.Select("en-US", []).Format("Sync.OfflineCount", 2), "files remain visible locally");
        StringAssert.Contains(code, "TransferProgress");
        StringAssert.Contains(code, "Sync.BytesTransferred");
        StringAssert.Contains(code, "Sync.BytesTotal");
    }

    [TestMethod]
    public void SyncTimesAndTransferCountsUseTheSelectedDisplayCulture()
    {
        var instant = new DateTimeOffset(2026, 12, 25, 15, 48, 0, TimeSpan.Zero);
        const string operation = "upload:ABC0123";
        foreach (var locale in ProductText.Languages)
        {
            var text = ProductText.Select(locale.Value, []);
            foreach (string key in new[] { "Sync.CursorDated", "Sync.NextAttempt" })
                StringAssert.Contains(text.Format(key, instant), instant.ToString("g", text.Culture));
            string display = text.Format("Sync.BytesTotal", text.LeftToRight(operation), 12345, 67890);
            StringAssert.Contains(display, text.IsRightToLeft ? $"\u2066{operation}\u2069" : operation);
            StringAssert.Contains(display, 12345.ToString("N0", text.Culture));
            StringAssert.Contains(display, 67890.ToString("N0", text.Culture));
        }
    }

    [TestMethod]
    [DataRow("SyncStatusPage", "SyncCursorFingerprint")]
    [DataRow("SyncStatusPage", "AvailabilityResolvedPath")]
    [DataRow("AboutPage", "AboutPackage")]
    [DataRow("QuickStartPage", "SetupSyncPath")]
    [DataRow("InstanceConfigurationPage", "SetupFolderPreview")]
    public void MachineValuesRemainSelectableAndLeftToRightInMirroredPages(string page, string automationId)
    {
        string path = Path.Combine(FindRepositoryRoot(), "src", "MirrorPulse.App", page + ".xaml");
        var field = XDocument.Load(path).Descendants().Single(element =>
            (string?)element.Attribute("AutomationProperties.AutomationId") == automationId);
        Assert.AreEqual("LeftToRight", (string?)field.Attribute("FlowDirection"));
        Assert.AreEqual("True", (string?)field.Attribute("IsTextSelectionEnabled"));
        Assert.AreEqual("Wrap", (string?)field.Attribute("TextWrapping"));
    }

    private static string FindRepositoryRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null && !File.Exists(Path.Combine(directory, "MirrorPulse.sln")))
        {
            directory = Directory.GetParent(directory)?.FullName;
        }

        return directory ?? throw new DirectoryNotFoundException("The MirrorPulse repository root was not found.");
    }
}
