using CfSharp;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp;

internal sealed partial class MirrorPulseRemount
{
    internal sealed record OnlineRestore(RemovalProjection Row, MirrorPulseNamespaceRetirementIntent Intent,
        RootRegistration Root, string BackendRemoteId, CloudPlaceholderIdentity Original);

    internal async Task ProjectOnlineAsync(IReadOnlyDictionary<string, OnlineRestore> releases, ICloudStateStore store,
        MirrorPulseNamespaceExecutionSession execution, MirrorPulseNamespaceActor actor, Action<RegistrationStage> phase,
        CancellationToken token)
    {
        if (releases.Count == 0) return;
        var resolver = new MirrorPulseRemoteIdentityResolver(catalog);
        var creator = new MirrorPulseNamespaceRemoteCreationCoordinator(fileSystem, catalog, router, execution, actor);
        foreach (var released in releases.Values)
        {
            phase(RegistrationStage.RestoreOnline);
            token.ThrowIfCancellationRequested();
            var file = fileSystem.GetFile(released.Row.Path);
            var parent = file.Parent ?? throw new InvalidDataException("An online file requires a direct parent.");
            await using var guard = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(parent, router, token).ConfigureAwait(false);
            var originalParent = await catalog.ReadNamespaceMemberAsync(released.Intent.ReleasedPlaceholder!.ParentMemberId, token).ConfigureAwait(false)
                ?? throw new InvalidDataException("The released parent membership is missing.");
            var facts = await guard.InspectAsync(token).ConfigureAwait(false);
            if (facts.LocalObject != originalParent.LocalObject || facts.LinkCount != 1 || !facts.IsDirectory)
                throw new InvalidDataException("The released file's parent changed.");
            var current = await file.InspectAsync(token).ConfigureAwait(false);
            var receipt = await catalog.ReadNamespaceRetirementAsync(released.Intent.OperationId, token).ConfigureAwait(false);
            if (receipt is null)
            {
                if (current.Exists)
                {
                    // An interruption before unregistering can leave the original online
                    // object. Its own binding and full identity must still be current.
                    await using var child = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(file, router, token).ConfigureAwait(false);
                    await RequireOnlineMemberAsync(released, parent, await child.InspectAsync(token).ConfigureAwait(false),
                        current, false, token).ConfigureAwait(false);
                    continue;
                }
                receipt = await catalog.RecordReleasedPlaceholderAsync(released.Intent, DateTimeOffset.UtcNow, token).ConfigureAwait(false);
            }
            if (receipt.Intent != released.Intent)
                throw new InvalidDataException("Remount cannot adopt another file's release.");
            var identity = await resolver.SelectReleasedSuccessorAsync(released.Root, released.BackendRemoteId,
                released.Original, receipt, token).ConfigureAwait(false);
            await TombstoneReleasedProjectionAsync(store, released, identity, token).ConfigureAwait(false);
            await creator.CreateReleasedAsync(receipt, BuildOnlineSpecification(released, identity), token).ConfigureAwait(false);
        }
    }

    private async Task RequireOnlineMemberAsync(OnlineRestore restore, CloudDirectory parent,
        MirrorPulseNamespacePermissionObject facts, CloudItemSnapshot snapshot, bool projected, CancellationToken token)
    {
        if (facts.LinkCount != 1 || facts.RelativePath != restore.Row.Path || facts.IsDirectory ||
            facts.OwnerSid != restore.Intent.OwnerSid || !snapshot.Exists || !snapshot.IsPlaceholder || snapshot.IsTombstone ||
            snapshot.LocalBinding is not { } binding ||
            facts.LocalObject != new MirrorPulseLocalFileBinding(binding.VolumeSerialNumber, binding.SyncRootFileId, binding.LocalFileId) ||
            snapshot.Length != restore.Row.Length || !MirrorPulseFileAvailability.IsClean(snapshot.SynchronizationState, snapshot.ModifiedDataSize))
            throw new InvalidDataException("An online file changed during registration recovery.");

        var release = await catalog.ReadNamespaceRetirementAsync(restore.Intent.OperationId, token).ConfigureAwait(false);
        if (release is null)
        {
            if (facts.LocalObject != restore.Intent.LocalObject || !snapshot.PlaceholderIdentity.Span.SequenceEqual(restore.Row.Identity))
                throw new InvalidDataException("An unexpected local object occupies the released name.");
            return;
        }
        if (release.Intent != restore.Intent || facts.LocalObject == restore.Intent.LocalObject)
            throw new InvalidDataException("The retired native binding does not belong to a new publication.");
        var identity = await new MirrorPulseRemoteIdentityResolver(catalog)
            .ReadCurrentAsync(restore.Root, restore.BackendRemoteId, restore.Original.RemoteRevision, token).ConfigureAwait(false);
        if (identity.ItemId == restore.Original.ItemId || !snapshot.PlaceholderIdentity.Span.SequenceEqual(identity.Encode()))
            throw new InvalidDataException("The recovered online file no longer has its selected successor identity.");
        var request = new CloudPlaceholderCreationRequest(restore.Intent.ReleasedPlaceholder!.PublicationId,
            BuildOnlineSpecification(restore, identity));
        var verified = await parent.RecoverPlaceholderCreationAsync(request, token).ConfigureAwait(false);
        if (verified is not { Status: CloudPlaceholderCreationRecoveryStatus.Recovered, Receipt: { } receipt } ||
            verified.OperationId != request.OperationId || receipt.Binding != binding)
            throw new InvalidDataException("A current file cannot substitute for the original online creation receipt.");
        if (projected)
        {
            var member = await catalog.ReadNamespaceMemberAsync(request.OperationId, token).ConfigureAwait(false);
            if (member is null || member.LocalObject != facts.LocalObject || member.ParentMemberId != restore.Intent.ReleasedPlaceholder.ParentMemberId ||
                (await catalog.ReadNamespaceMemberIdentityAsync(member.MemberId, token).ConfigureAwait(false)).ItemId != identity.ItemId)
                throw new InvalidDataException("The original online publication is not registered.");
        }
    }

    private static CloudFilePlaceholderSpec BuildOnlineSpecification(OnlineRestore restore, CloudPlaceholderIdentity identity) =>
        CloudFilePlaceholderSpec.CreateBuilder(Path.GetFileName(restore.Row.Path), identity, restore.Row.Length!.Value)
            .WithInSyncState(true).WithInitialAvailability(CloudAvailabilityTarget.OnlineOnly).Build();

    private static async Task TombstoneReleasedProjectionAsync(ICloudStateStore store, OnlineRestore restore,
        CloudPlaceholderIdentity successor, CancellationToken token)
    {
        await using var transaction = await store.BeginTransactionAsync(token).ConfigureAwait(false);
        var original = await transaction.Items.GetByItemIdAsync(restore.Original.ItemId, token).ConfigureAwait(false);
        if (original is null || original.Kind != CloudItemKind.File || original.RemoteId != restore.Original.RemoteId ||
            original.RemoteRevision != restore.Original.RemoteRevision || original.RelativePath.Replace('\\', '/') != restore.Row.Path)
            throw new InvalidDataException("The original CfSharp projection no longer matches the confirmed release.");
        var occupant = await transaction.Items.GetByRelativePathAsync(original.RelativePath, token).ConfigureAwait(false);
        if (occupant is null || occupant.ItemId != original.ItemId && (!original.IsTombstone || occupant.ItemId != successor.ItemId))
            throw new InvalidDataException("Another projection owns the released path.");
        if (!original.IsTombstone)
            await transaction.Items.UpsertAsync(new(original.ItemId, original.RemoteId, original.RelativePath, original.Kind,
                original.RemoteRevision, original.LocalFileId, true, DateTimeOffset.UtcNow), token).ConfigureAwait(false);
        await transaction.CommitAsync(token).ConfigureAwait(false);
    }
}
