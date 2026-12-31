namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class WinUiAppShellTests
{
    [TestMethod]
    public void CaptionBackingFollowsTheXamlThemeWithoutInterceptingTitleBarInput()
    {
        var root = Path.Combine(TestRepository.FindRepositoryRoot(), "src/MirrorPulse.App");
        var window = System.Xml.Linq.XDocument.Load(Path.Combine(root, "MainWindow.xaml"));
        var title = window.Descendants().Single(node => node.Name.LocalName == "TitleBar");
        var backing = title.ElementsBeforeSelf().Last();
        Assert.AreEqual("Border", backing.Name.LocalName);
        Assert.AreEqual((string?)title.Attribute("Grid.Row") ?? "0", (string?)backing.Attribute("Grid.Row") ?? "0");
        Assert.AreEqual("False", (string?)backing.Attribute("IsHitTestVisible"));
        Assert.AreEqual("{ThemeResource SolidBackgroundFillColorBaseBrush}", (string?)backing.Attribute("Background"));
    }

    [TestMethod]
    public void ShellRetainsHomeAndBackKeyboardAccelerators()
    {
        var root = Path.Combine(TestRepository.FindRepositoryRoot(), "src/MirrorPulse.App");
        var window = System.Xml.Linq.XDocument.Load(Path.Combine(root, "MainWindow.xaml"));
        var bindings = window.Descendants().Single(node => node.Name.LocalName == "NavigationView.KeyboardAccelerators")
            .Elements().Select(node => ((string?)node.Attribute("Key"), (string?)node.Attribute("Modifiers"), (string?)node.Attribute("Invoked")))
            .ToArray();
        Assert.IsTrue(bindings.Contains(("Number1", "Control", "Route_Invoked")));
        Assert.IsTrue(bindings.Contains(("Left", "Menu", "Back_Invoked")));
    }

    [TestMethod]
    public void WinUiAppShellUsesSelfContainedWindowsAppSdkAndBothSupportedRuntimes()
    {
        var root = Path.Combine(TestRepository.FindRepositoryRoot(), "src/MirrorPulse.App");
        var project = File.ReadAllText(Path.Combine(root, "MirrorPulse.App.csproj"));

        StringAssert.Contains(project, "<UseWinUI>true</UseWinUI>");
        StringAssert.Contains(project, "<EnableMsixTooling>true</EnableMsixTooling>");
        StringAssert.Contains(project, "<RuntimeIdentifiers>win-x64;win-arm64</RuntimeIdentifiers>");
        StringAssert.Contains(project, "Microsoft.WindowsAppSDK");
        Assert.IsTrue(File.Exists(Path.Combine(root, "App.xaml")));
        Assert.IsTrue(File.Exists(Path.Combine(root, "MainWindow.xaml")));
        StringAssert.Contains(project, "<WindowsPackageType>None</WindowsPackageType>");
        StringAssert.Contains(project, "<WindowsAppSDKSelfContained");
        Assert.IsTrue(File.Exists(Path.Combine(root, "Assets", "AppIcon.ico")));
        Assert.IsFalse(File.Exists(Path.Combine(root, "Package.appxmanifest")));
    }
}
