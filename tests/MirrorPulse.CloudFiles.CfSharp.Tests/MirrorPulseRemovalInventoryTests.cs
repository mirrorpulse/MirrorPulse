using CfSharp;

namespace MirrorPulse.CloudFiles.CfSharp.Tests;

[TestClass]
public sealed class MirrorPulseRemovalInventoryTests
{
    [TestMethod]
    public void PreviewBindsEveryObjectAndVersionRegardlessOfEnumerationOrder()
    {
        var file = new MirrorPulseRemovalInventory.Entry("Docs/data", Guid.NewGuid(), Guid.NewGuid(),
            new(7, Guid.NewGuid(), Guid.NewGuid()), false, 100, DateTimeOffset.UtcNow, "OnlineOnly", "InSync",
            "v1", new string('A', 64), 0);
        var other = file with { Path = "Docs/other", MemberId = Guid.NewGuid() };
        string expected = MirrorPulseRemovalInventory.Fingerprint([file, other]);
        Assert.AreEqual(expected, MirrorPulseRemovalInventory.Fingerprint([other, file]));
        foreach (var changed in new[]
        {
            file with { Binding = file.Binding with { LocalFileId = Guid.NewGuid() } },
            file with { Revision = "v2" }, file with { ParentId = Guid.NewGuid() }, file with { Path = "Docs/Data" },
            file with { Availability = "FullyAvailable" }, file with { ModifiedBytes = 1 },
            file with { IdentitySha256 = new string('B', 64) }, file with { LastWriteTime = file.LastWriteTime?.AddTicks(1) },
        })
            Assert.AreNotEqual(expected, MirrorPulseRemovalInventory.Fingerprint([changed, other]));
    }

    [TestMethod]
    public void CountsDirtyFilesSeparatelyAndReservesTheWholePartialFile()
    {
        var counts = new MirrorPulseRemovalInventory()
            .AddFile(CloudContentAvailability.FullyAvailable, 1024, true)
            .AddFile(CloudContentAvailability.OnlineOnly, 80, false)
            .AddFile(CloudContentAvailability.PartiallyAvailable, 120, true)
            .AddFile(CloudContentAvailability.NotApplicable, 0, false)
            .AddFile(CloudContentAvailability.OnlineOnly, null, false);
        Assert.AreEqual(new MirrorPulseRemovalInventory(1, 1, 1, 2, 2, 200), counts);
    }

    [TestMethod]
    public void SizeOverflowCannotProduceAnApparentlyAffordablePreview()
    {
        var counts = new MirrorPulseRemovalInventory(HydrationUpperBoundBytes: long.MaxValue);
        Assert.ThrowsExactly<OverflowException>(() => counts.AddFile(CloudContentAvailability.PartiallyAvailable, 1, false));
    }
}
