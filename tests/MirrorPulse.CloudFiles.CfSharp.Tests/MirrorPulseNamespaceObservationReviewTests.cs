using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.State;

namespace MirrorPulse.CloudFiles.CfSharp.Tests;

[TestClass]
public sealed class MirrorPulseNamespaceObservationReviewTests
{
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
