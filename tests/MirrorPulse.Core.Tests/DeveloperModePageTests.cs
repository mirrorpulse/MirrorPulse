using MirrorPulse.Core.Localization;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class DeveloperModePageTests
{
    [TestMethod]
    public void DeveloperModePageWarnsAboutUnsignedPackages()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/MirrorPulse.App/DeveloperModePage.xaml"));
        var content = File.ReadAllText(path);

        Assert.DoesNotContain("ToggleSwitch", content, StringComparison.Ordinal);
        StringAssert.Contains(content, "UnsignedPackageWarning");
        StringAssert.Contains(content, "Trust.UnsignedHelp");
        StringAssert.Contains(ProductText.Select("en-US", []).Get("Trust.UnsignedHelp"), "Unsigned .mpadapter packages");
    }
}
