using MirrorPulse.Host;
using Windows.ApplicationModel;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class StartupSettingsPageTests
{
    [TestMethod]
    public void OnlyExplicitlyEnabledWindowsStatesReportStartup()
    {
        Assert.IsFalse(EditionStartup.IsEnabled(null));
        Assert.IsFalse(EditionStartup.IsEnabled(StartupTaskState.Disabled));
        Assert.IsFalse(EditionStartup.IsEnabled(StartupTaskState.DisabledByUser));
        Assert.IsFalse(EditionStartup.IsEnabled(StartupTaskState.DisabledByPolicy));
        Assert.IsTrue(EditionStartup.IsEnabled(StartupTaskState.Enabled));
        Assert.IsTrue(EditionStartup.IsEnabled(StartupTaskState.EnabledByPolicy));
    }

    [TestMethod]
    public void StartupSettingsPageExposesOptionalStartupAndSyncRoot()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/MirrorPulse.App/StartupSettingsPage.xaml"));
        var content = File.ReadAllText(path);

        StringAssert.Contains(content, "StartWithWindowsToggle");
        StringAssert.Contains(content, "SyncRootNameText");
        StringAssert.Contains(content, "MirrorPulse");
        StringAssert.Contains(content, "StartupStatusBar");
    }
}
