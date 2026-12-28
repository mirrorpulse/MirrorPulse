using MirrorPulse.Core.Packaging;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class DesktopReleaseChannelTests
{
    [TestMethod]
    public void OnlyStandardBuildsOpenTheOfficialReleaseChannel()
    {
        using var client = new HttpClient();
        var standard = new DesktopUpdates(client, ProductInfo.Edition, null, "arm64", "1.0.0");
        Assert.AreEqual(new Uri("https://github.com/mirrorpulse/MirrorPulse/releases"), standard.Releases);
        foreach (var id in new[] { "sample-drive", "standard-plus" })
        {
            var custom = new MirrorPulseEdition(id, "Example", Guid.NewGuid());
            Assert.IsNull(new DesktopUpdates(client, custom, null, "x64", "1.0.0").Releases);
        }
    }
}
