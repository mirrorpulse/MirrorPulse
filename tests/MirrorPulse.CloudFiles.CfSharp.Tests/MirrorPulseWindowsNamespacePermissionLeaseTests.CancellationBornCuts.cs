using System.Text.Json;
using CfSharp;
using MirrorPulse.CloudFiles.CfSharp;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp.Tests;

public sealed partial class MirrorPulseWindowsNamespacePermissionLeaseTests
{
    private sealed record CancellationBornCut(MirrorPulseNamespaceBornMemberRecoveryAction Action,
        MirrorPulseNamespaceBornMemberRecoveryCompletion? Completion);

    private static async Task<CancellationBornCut> InterruptOriginalCancellationBornFixtureAsync(CloudFileSystem fileSystem,
        MirrorPulseProductCatalog catalog, MirrorPulseRootRouter router, MirrorPulseNamespaceExecutionSession execution,
        MirrorPulseNamespaceActor actor, MirrorPulseInstanceScheduler scheduler, MirrorPulseNamespacePermissionCoordinator permissions,
        RootRegistration root, Guid operationId, MirrorPulseNamespaceBornMemberRecoveryCheckpoint cut, CancellationToken token)
    {
        var plan = await catalog.ReadRootLabelPendingPermissionRecoveryAsync(operationId, token);
        Assert.IsNotNull(plan); Assert.IsEmpty(plan.PendingOriginals); Assert.HasCount(2, plan.BornMembers);
        Guid memberId = plan.BornMembers[0];
        var before = await catalog.ReadNamespaceInitializationStatusAsync(plan.Owner.InitializationOperationId, token);
        var originalHistory = await catalog.ReadNamespaceBornMemberRecoveryActionsAsync(memberId, token);
        bool reached = false, verifiedOriginalDescriptor = false;
        var recovery = new MirrorPulseRootLabelCancellationRecoveryCoordinator(fileSystem, catalog, router, execution, actor, scheduler, permissions)
        {
            BornCheckpoint = async (point, stop) =>
            {
                if (point == MirrorPulseNamespaceBornMemberRecoveryCheckpoint.AfterActionPrepared)
                {
                    // A new role must not change the user's inherited access. Inspect
                    // the original object without manufacturing an ACL change.
                    var actions = await catalog.ReadNamespaceBornMemberRecoveryActionsAsync(memberId, stop);
                    var prepared = actions[^1];
                    Assert.AreEqual(new MirrorPulseNamespaceBornRootLabelRecoveryOwner(operationId, plan.Owner), prepared.RootLabelRecoveryOwner);
                    var child = prepared.Child;
                    Assert.IsTrue(MirrorPulseNamespacePermissionDescriptor.MatchesNativeReadback(
                        prepared.TargetDacl, child.BirthProtection!.Verification.Dacl));
                    CloudItem item = child.Member.IsDirectory ? fileSystem.GetDirectory(child.Location.RelativePath) : fileSystem.GetFile(child.Location.RelativePath);
                    await using var lease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(item, router, stop);
                    var actual = await lease.InspectAsync(stop);
                    Assert.AreEqual(child.Member.LocalObject, actual.LocalObject);
                    Assert.AreEqual(child.Member.OwnerSid, actual.OwnerSid);
                    Assert.AreEqual(child.Location.RelativePath, actual.RelativePath);
                    Assert.AreEqual(child.Member.RootId, actual.RootId);
                    Assert.AreEqual(child.Member.IsDirectory, actual.IsDirectory);
                    Assert.AreEqual(1u, actual.LinkCount);
                    Assert.IsTrue(MirrorPulseNamespacePermissionDescriptor.MatchesNativeReadback(prepared.TargetDacl, actual.Dacl));
                    verifiedOriginalDescriptor = true;
                }
                if (point != cut) return;
                reached = true;
                throw new IOException("Deliberate original cancellation born recovery interruption.");
            }
        };
        // Match the Host ownership order. This scope never grants current readiness.
        await using var work = new MirrorPulseNamespaceWorkAdmission([root.RootId]);
        await using (await work.WaitForRecoveryAsync([root.RootId], token))
        {
            _ = await Assert.ThrowsExactlyAsync<IOException>(() => scheduler.RunAsync<int>(root.InstanceId, async admitted =>
            {
                await recovery.ReplayAsync(operationId, admitted);
                return 0;
            }, token).AsTask());
        }
        Assert.IsTrue(reached); Assert.IsFalse(work.IsAdmitted(root.RootId));
        Assert.IsTrue(verifiedOriginalDescriptor);
        var history = await catalog.ReadNamespaceBornMemberRecoveryActionsAsync(memberId, token);
        Assert.HasCount(originalHistory.Count + 1, history);
        foreach (var original in originalHistory)
            Assert.AreEqual(JsonSerializer.Serialize(original), JsonSerializer.Serialize(history.Single(value => value.ActionId == original.ActionId)));
        var action = history[^1];
        Assert.AreEqual(2, action.Version); Assert.AreEqual(plan.Owner.InitializationOperationId, action.InitializationOperationId);
        Assert.AreEqual(new MirrorPulseNamespaceBornRootLabelRecoveryOwner(operationId, plan.Owner), action.RootLabelRecoveryOwner);
        var completion = await catalog.ReadNamespaceBornMemberRecoveryCompletionAsync(action.ActionId, token);
        if (cut == MirrorPulseNamespaceBornMemberRecoveryCheckpoint.AfterCompletionRecorded) Assert.IsNotNull(completion);
        else Assert.IsNull(completion);
        Assert.AreEqual(JsonSerializer.Serialize(before), JsonSerializer.Serialize(await catalog.ReadNamespaceInitializationStatusAsync(plan.Owner.InitializationOperationId, token)));
        Assert.AreEqual(plan.Owner, await catalog.ReadRootLabelCancellationRecoveryOwnerAsync(operationId, token));
        Assert.IsNull(await catalog.ReadUnsealedRootLabelCancellationAsync(operationId, token));
        Assert.IsNull(await catalog.ReadNamespaceMemberMoveAsync(operationId, token));
        Assert.IsTrue((await catalog.ReadNamespaceDispatchFencedRootsAsync(token)).Contains(root.RootId));
        return new(action, completion);
    }
}
