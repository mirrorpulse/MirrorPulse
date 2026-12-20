using CfSharp;

namespace MirrorPulse.CloudFiles.CfSharp.Tests;

[TestClass]
public sealed class MirrorPulseRemovalInventoryTests
{
    [TestMethod]
    public void OnlyConfirmedHydrationChangesCanCrossTheDrainBoundary()
    {
        var cold = new MirrorPulseRemovalInventory.Entry("Docs/cold", Guid.NewGuid(), Guid.NewGuid(),
            new(7, Guid.NewGuid(), Guid.NewGuid()), false, 100, DateTimeOffset.UtcNow, "OnlineOnly", "InSync",
            "v1", new string('A', 64), 0);
        var partial = cold with { Availability = "PartiallyAvailable" };
        var full = cold with { Availability = "FullyAvailable" };
        static MirrorPulseRemovalInventory Current(MirrorPulseRemovalInventory.Entry entry) =>
            new() { InventorySha256 = MirrorPulseRemovalInventory.Fingerprint([entry]) };
        Assert.AreEqual(200L, MirrorPulseRemovalInventory.RequiredHydrationBytes([cold, partial, full], false));
        Assert.AreEqual(100L, MirrorPulseRemovalInventory.RequiredHydrationBytes([cold, partial, full], true));
        Assert.ThrowsExactly<InvalidDataException>(() => MirrorPulseRemovalInventory.RequiredHydrationBytes([partial with { Length = null }], true));
        Assert.ThrowsExactly<OverflowException>(() => MirrorPulseRemovalInventory.RequiredHydrationBytes([cold with { Length = long.MaxValue }, partial], false));
        Current(full).RequireMaterialized([cold], [full], false);
        Current(full).RequireMaterialized([partial], [full], true);
        Current(cold).RequireMaterialized([cold], [cold], true);
        Assert.ThrowsExactly<InvalidOperationException>(() => Current(cold).RequireMaterialized([cold], [cold], false));
        Assert.ThrowsExactly<InvalidOperationException>(() => Current(partial).RequireMaterialized([partial], [partial], true));
        Assert.ThrowsExactly<InvalidOperationException>(() => Current(full).RequireMaterialized([cold], [full], true));
        Assert.ThrowsExactly<InvalidOperationException>(() => Current(full).RequireMaterialized([cold with { Revision = "v2" }], [full], false));
        Assert.ThrowsExactly<InvalidOperationException>(() => (Current(full) with { Unsynced = 1 }).RequireMaterialized([cold], [full], false));
        Assert.ThrowsExactly<InvalidDataException>(() => Current(full).RequireMaterialized([cold], [], false));
    }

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
        Assert.AreEqual(new MirrorPulseRemovalInventory(1, 1, 1, 2, 2, 200) { ReleaseHydrationUpperBoundBytes = 120 }, counts);
    }

    [TestMethod]
    public void SizeOverflowCannotProduceAnApparentlyAffordablePreview()
    {
        var counts = new MirrorPulseRemovalInventory(HydrationUpperBoundBytes: long.MaxValue);
        Assert.ThrowsExactly<OverflowException>(() => counts.AddFile(CloudContentAvailability.PartiallyAvailable, 1, false));
    }
}
