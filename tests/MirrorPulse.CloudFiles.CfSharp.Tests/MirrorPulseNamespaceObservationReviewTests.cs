using CfSharp;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.State;

namespace MirrorPulse.CloudFiles.CfSharp.Tests;

[TestClass]
public sealed class MirrorPulseNamespaceObservationReviewTests
{
    [TestMethod]
    public void OrdinarySaveRequiresTheOriginalLiveRemoteIdentityVersionPathAndLocalFile()
    {
        var member = Guid.NewGuid();
        var item = Guid.NewGuid();
        var observed = new MirrorPulseNamespaceMemberInspection(member, Guid.NewGuid(), RootId.New(), "Docs/file",
            false, null, DateTimeOffset.UtcNow)
        { OrdinaryFileId = 98, RegisteredBinding = new(4, Guid.NewGuid(), new Guid(98, 0, 0, new byte[8])) };
        var identity = new MirrorPulseNamespaceMemberIdentity(member, item, "remote", null, null, null);
        CloudItemState Saved(long? local = 98, string? revision = "revision", string path = "Docs/file",
            string remote = "remote", bool deleted = false) =>
            new(item, remote, path, CloudItemKind.File, revision, local, deleted, DateTimeOffset.UtcNow);
        var saved = Saved();
        bool Matches(CloudItemState? row) => MirrorPulseNamespaceObservationReview.MatchesOrdinaryUpdate(observed, identity, row, item);
        Assert.IsTrue(Matches(saved));
        Assert.IsFalse(Matches(null));
        Assert.IsTrue(Matches(Saved(local: null)));
        foreach (var mismatch in new[]
        {
            observed with { RegisteredBinding = null },
            observed with { RegisteredBinding = observed.RegisteredBinding with { LocalFileId = new Guid(98, 0, 0, [1, 0, 0, 0, 0, 0, 0, 0]) } },
            observed with { OrdinaryFileId = 99 },
            observed with { OrdinaryFileId = null }
        })
            Assert.IsFalse(MirrorPulseNamespaceObservationReview.MatchesOrdinaryUpdate(mismatch, identity, Saved(local: null), item));
        Assert.IsFalse(Matches(Saved(local: 99)));
        Assert.IsFalse(Matches(Saved(revision: null)));
        Assert.IsFalse(Matches(Saved(path: "Docs/File")));
        Assert.IsFalse(Matches(Saved(remote: "other")));
        Assert.IsFalse(Matches(Saved(deleted: true)));
        Assert.IsFalse(MirrorPulseNamespaceObservationReview.MatchesOrdinaryUpdate(observed, identity, saved, Guid.NewGuid()));
        Assert.IsFalse(MirrorPulseNamespaceObservationReview.MatchesOrdinaryUpdate(
            observed with { NativeItemId = Guid.NewGuid() }, identity, saved, item));
    }

    [TestMethod]
    public void LooseRootChildrenCannotBeReclassifiedByCaseOrEscapeTheirScope()
    {
        Assert.AreEqual(MirrorPulseNamespaceObservationReview.UnassignedNameId("Files"),
            MirrorPulseNamespaceObservationReview.UnassignedNameId("files"));
        foreach (string invalid in new[] { "", ".", "..", "Files/child", @"Files\child" })
            Assert.ThrowsExactly<InvalidDataException>(() => MirrorPulseNamespaceObservationReview.UnassignedNameId(invalid));
    }

    [TestMethod]
    public void UnregisteredReplacementsAndUnsettledMovesCannotBorrowANameOrAnIdentity()
    {
        var root = RootId.New();
        var member = Guid.NewGuid();
        var parent = Guid.NewGuid();
        var item = Guid.NewGuid();
        var observed = new MirrorPulseNamespaceMemberInspection(member, parent, root, "Docs/file", false, item, DateTimeOffset.UtcNow)
        { NativeRemoteId = "remote" };
        var location = new MirrorPulseNamespaceMemberLocation(member, parent, "Docs/file", null);
        var identity = new MirrorPulseNamespaceMemberIdentity(member, item, "remote", null, null, null);
        bool Matches(MirrorPulseNamespaceMemberInspection actual) =>
            MirrorPulseNamespaceObservationReview.Matches(actual, root, "Docs/file", false, location, identity);
        Assert.IsTrue(Matches(observed));
        Assert.IsFalse(Matches(observed with { NativeRemoteId = null }));
        Assert.IsFalse(Matches(observed with { NativeRemoteId = "Remote" }));
        Assert.IsFalse(Matches(observed with { MemberId = Guid.NewGuid() }));
        Assert.IsFalse(Matches(observed with { ActualParentMemberId = Guid.NewGuid() }));
        Assert.IsFalse(Matches(observed with { RootId = RootId.New() }));
        Assert.IsFalse(Matches(observed with { RelativePath = "Docs/File" }));
        Assert.IsFalse(Matches(observed with { NativeItemId = null }));
        Assert.IsFalse(Matches(observed with { NativeItemId = Guid.NewGuid() }));
        Assert.IsFalse(Matches(observed with { IsDirectory = true }));
        Assert.IsFalse(MirrorPulseNamespaceObservationReview.Matches(observed, root, "Docs/file", false,
            location with { RelativePath = "Docs/original" }, identity));
        Assert.IsFalse(MirrorPulseNamespaceObservationReview.Matches(observed, root, "Docs/file", false, location,
            identity with { RemoteId = null }));
    }
}
