using CfSharp;
using MirrorPulse.CloudFiles.CfSharp;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.State;

namespace MirrorPulse.Core.Tests;

public sealed partial class MirrorPulseNamespaceBirthCatalogTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LocalReleaseSelectsOneSuccessorWithoutReusingItsOldMemberOrRemoteDeletion(bool scoped)
    {
        using var fixture = new Fixture();
        MirrorPulseNamespaceRetirementIntent intent;
        MirrorPulseRemoteIdentityGeneration selection;
        RootRegistration root;
        CloudPlaceholderIdentity original;
        CloudPlaceholderIdentity successor;

        await using (var catalog = await MirrorPulseProductCatalog.OpenAsync(fixture.Paths))
        {
            var setup = await PrepareCanonicalResolverSourceAsync(catalog, scoped);
            root = setup.Root;
            var resolver = new MirrorPulseRemoteIdentityResolver(catalog);
            var source = setup.Plan.Source;
            var member = source.Context.Member;
            original = await resolver.ReadCurrentAsync(root, "backend-file", "accepted");
            Assert.AreEqual(source.Identity.ItemId, original.ItemId);
            Assert.AreEqual(source.Identity.RemoteId, original.RemoteId);
            var record = new MirrorPulseReleasedPlaceholderReference(Guid.NewGuid(), new string('A', 64), Guid.NewGuid(),
                source.Context.Location.ParentMemberId!.Value, root.InstanceId, root.UniquenessKey,
                original.ItemId, original.RemoteId, "accepted");
            intent = new(4, Guid.NewGuid(), member.MemberId, root.RootId, member.LocalObject, source.Context.Location.RelativePath,
                member.IsDirectory, member.OwnerSid, source.Context.Protection.RoleSid, setup.Plan.PreparedAt.AddSeconds(1))
            { ReleasedPlaceholder = record };

            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => catalog.PrepareNamespaceRetirementAsync(intent));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => catalog.RecordReleasedPlaceholderAsync(intent with
            { ReleasedPlaceholder = record with { OriginalItemId = Guid.NewGuid() } }, intent.PreparedAt, default));
            Assert.AreEqual(member, await catalog.ReadNamespaceMemberByBindingAsync(member.LocalObject));
            var retired = await catalog.RecordReleasedPlaceholderAsync(intent, intent.PreparedAt.AddSeconds(1), default);
            Assert.AreEqual(MirrorPulseNamespaceRetirementPhase.Completed, retired.Phase);
            Assert.IsNull(await catalog.ReadNamespaceMemberChildAsync(record.ParentMemberId, Path.GetFileName(intent.RelativePath)));
            Assert.AreEqual(member, await catalog.ReadNamespaceMemberByBindingAsync(member.LocalObject));
            Assert.IsEmpty(await catalog.ReadNamespaceRemoteRetirementGenerationsAsync(original.ItemId));
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => resolver.RequireCurrentAsync(root, original).AsTask());
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => resolver.ResolveAsync(root, "backend-file", "accepted").AsTask());
            Guid generation = Guid.NewGuid();
            successor = new CloudPlaceholderIdentity(Guid.NewGuid(), "opaque-successor-address", "accepted");
            selection = new(5, root.RootId, root.InstanceId, root.UniquenessKey, original.ItemId, original.RemoteId,
                null, generation, original.ItemId, original.RemoteId, successor.ItemId, successor.RemoteId, Guid.Empty,
                retired.OperationId, retired.ReleasedSourceNameEpoch!.Value, intent.PreparedAt.AddSeconds(2));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                catalog.SelectRemoteIdentityGenerationAsync(selection with { RetiredNameEpoch = selection.RetiredNameEpoch + 1 }));
            Assert.AreEqual(selection, await catalog.SelectRemoteIdentityGenerationAsync(selection));
        }

        await using var reopened = await MirrorPulseProductCatalog.OpenAsync(fixture.Paths);
        var prior = await reopened.RecordReleasedPlaceholderAsync(intent, intent.PreparedAt.AddHours(1), default);
        Assert.AreEqual(intent.PreparedAt.AddSeconds(1), prior.CompletedAt);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => reopened.RecordReleasedPlaceholderAsync(intent with
        { ReleasedPlaceholder = intent.ReleasedPlaceholder! with { PlanSha256 = new string('B', 64) } }, intent.PreparedAt, default));
        Assert.AreEqual(selection, await reopened.SelectRemoteIdentityGenerationAsync(selection));
        Assert.AreEqual(selection, await reopened.ReadRemoteIdentityGenerationAsync(root.RootId, original.ItemId));
        Assert.AreEqual(successor.ItemId, selection.ItemId);
        Assert.AreEqual(intent.LocalObject, (await reopened.ReadNamespaceMemberAsync(intent.MemberId))!.LocalObject);
    }
}
