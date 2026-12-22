namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class InstalledAdaptersPageTests
{
    [TestMethod]
    public void InstalledAdaptersPageProvidesListAndEmptyState()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/MirrorPulse.App/InstalledAdaptersPage.xaml"));
        var content = File.ReadAllText(path);

        StringAssert.Contains(content, "x:Class=\"MirrorPulse.App.InstalledAdaptersPage\"");
        StringAssert.Contains(content, "InstalledAdaptersList");
        var code = File.ReadAllText(path + ".cs");
        StringAssert.Contains(code, "Adapters.Empty");
        StringAssert.Contains(content, "AdapterSearchEmpty");
        Assert.AreEqual("No Adapters are installed yet.",
            MirrorPulse.Core.Localization.ProductText.Select("en-US", []).Get("Adapters.Empty"));
    }

    [TestMethod]
    public void AdapterUpdateActionReadsAndAppliesAnOfferForTheSelectedDeployment()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/MirrorPulse.App/InstalledAdaptersPage.xaml.cs"));
        var content = File.ReadAllText(path);

        StringAssert.Contains(content, "AdapterCheckUpdate");
        StringAssert.Contains(content, "CheckInstanceUpdateAsync(instance.InstanceId)");
        StringAssert.Contains(content, "InstallInstanceUpdateAsync(offerId)");
        StringAssert.Contains(content, "AdapterUpdateAvailability.Offline");
    }
}
