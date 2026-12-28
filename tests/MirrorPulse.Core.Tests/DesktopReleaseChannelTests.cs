using MirrorPulse.App;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class DesktopReleaseChannelTests
{
    [TestMethod]
    public void OnlyStandardBuildsOpenTheOfficialReleaseChannel()
    {
        Assert.AreEqual(new Uri("https://github.com/mirrorpulse/MirrorPulse/releases"), DesktopReleaseChannel.ForEdition("standard"));
        Assert.IsNull(DesktopReleaseChannel.ForEdition("sample-drive"));
        Assert.IsNull(DesktopReleaseChannel.ForEdition("standard-plus"));
        Assert.IsNull(DesktopReleaseChannel.ForEdition(""));
    }
}
