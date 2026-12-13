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
        StringAssert.Contains(code, "Welcome.Text = $\"Welcome to {ProductInfo.Name}\"");
        StringAssert.Contains(code, "GetStartedButton.Content = \"Open storage\"");
        StringAssert.Contains(content, "Your data stays local");
        StringAssert.Contains(content, "GetStartedButton");
        StringAssert.Contains(content, "GetStartedButton_Click");
    }
}
