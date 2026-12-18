using CfSharp;

namespace MirrorPulse.CloudFiles.CfSharp.Tests;

[TestClass]
public sealed class MirrorPulseRemovalInventoryTests
{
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
