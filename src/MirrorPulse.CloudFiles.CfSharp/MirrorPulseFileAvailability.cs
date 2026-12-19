using System.Runtime.Versioning;
using CfSharp;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Diagnostics;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp;

[SupportedOSPlatform("windows10.0.26100")]
internal sealed class MirrorPulseFileAvailability(MirrorPulseProductCatalog catalog, MirrorPulseRootRouter router,
    MirrorPulseNamespaceExecutionSession execution, MirrorPulseNamespaceActor actor, Func<InstanceId, bool> mayDispatch)
{
    public AvailabilityStage Stage { get; private set; } = AvailabilityStage.Admission;

    public ValueTask<bool> ChangeAsync(CloudFile file, RootRegistration root, ICloudStateStore store, bool pin,
        Action beginCommit, CancellationToken cancellationToken) =>
        actor.RunAsync(async token => await execution.RunNormalUserOperationAsync(async () =>
        {
            actor.AssertAccess();
            RequireActive(root);
            Stage = AvailabilityStage.Membership;
            await using var lease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(file, router, token)
                .ConfigureAwait(false);
            var facts = await lease.InspectAsync(token).ConfigureAwait(false);
            var member = await catalog.ReadNamespaceMemberByBindingAsync(facts.LocalObject, token).ConfigureAwait(false);
            if (facts.IsDirectory || facts.LinkCount != 1 || facts.RootId != root.RootId || member is null ||
                member.IsDirectory || member.RootId != root.RootId || member.OwnerSid != facts.OwnerSid)
                throw new InvalidDataException("Availability requires a registered single-link file.");

            Stage = AvailabilityStage.Binding;
            var before = await file.InspectAsync(token).ConfigureAwait(false);
            if (!before.Exists || before.IsTombstone || !before.IsPlaceholder || before.ItemId is not { } itemId ||
                before.LocalBinding is not { } binding || before.PlaceholderIdentity.IsEmpty ||
                facts.LocalObject != new MirrorPulseLocalFileBinding(binding.VolumeSerialNumber, binding.SyncRootFileId, binding.LocalFileId))
                throw new InvalidDataException("The selected placeholder binding changed.");

            Stage = AvailabilityStage.Identity;
            var identity = await catalog.ReadNamespaceMemberIdentityAsync(member.MemberId, token).ConfigureAwait(false);
            if (identity.ItemId != itemId || identity.RemoteId != before.RemoteId)
                throw new InvalidDataException("The retained member identity does not match this placeholder.");
            var route = router.Resolve(file.FullPath, before.PlaceholderIdentity.Span);
            if (route.InstanceId != root.InstanceId || route.RootKey != root.UniquenessKey)
                throw new InvalidDataException("The selected deployment changed.");
            await router.RequireCurrentCallbackAsync(route, before.PlaceholderIdentity, token).ConfigureAwait(false);
            Stage = AvailabilityStage.Recovery;
            if ((await catalog.ReadNamespaceDispatchFencedRootsAsync(token).ConfigureAwait(false)).Contains(root.RootId))
                throw new InvalidOperationException("The deployment is recovering a namespace operation.");
            if (!pin)
                await RequireReleasableAsync(store, root, route, facts, before, itemId, token).ConfigureAwait(false);

            Stage = AvailabilityStage.Revalidation;
            var current = await file.InspectAsync(token).ConfigureAwait(false);
            if (current.LocalBinding != before.LocalBinding || current.IsTombstone ||
                !current.PlaceholderIdentity.Span.SequenceEqual(before.PlaceholderIdentity.Span) ||
                current.Length != before.Length || current.LastWriteTime != before.LastWriteTime ||
                !pin && !Clean(current))
                throw new InvalidOperationException("The file changed during availability checks.");
            RequireActive(root);
            token.ThrowIfCancellationRequested();
            // CfSharp can change the pin before its synchronous content step. Do not
            // report cancellation after a native substep may already have committed.
            beginCommit();
            Stage = AvailabilityStage.NativeChange;
            var change = await file.SetAvailabilityAsync(pin ? CloudAvailabilityTarget.AlwaysAvailable :
                CloudAvailabilityTarget.OnlineOnly, CancellationToken.None).ConfigureAwait(false);
            Stage = AvailabilityStage.Confirmation;
            var after = change.Snapshot;
            if (after.LocalBinding != before.LocalBinding || after.ItemId != itemId ||
                after.ContentAvailability != (pin ? CloudContentAvailability.FullyAvailable : CloudContentAvailability.OnlineOnly) ||
                after.PinState != (pin ? CloudPinState.Pinned : CloudPinState.Unpinned))
                throw new IOException("Windows did not confirm the requested availability.");
            return true;
        }).ConfigureAwait(false), cancellationToken);

    private void RequireActive(RootRegistration root)
    {
        if (root.State != RootRegistrationState.Active || router.FindRegistration(root.RootId) != root || !mayDispatch(root.InstanceId))
            throw new InvalidOperationException("Availability requires an enabled deployment.");
    }

    private static bool Clean(CloudItemSnapshot snapshot) =>
        IsClean(snapshot.SynchronizationState, snapshot.ModifiedDataSize);

    internal static bool IsClean(CloudSynchronizationState state, long? modifiedBytes) =>
        state == CloudSynchronizationState.InSync && modifiedBytes == 0;

    internal async Task RequireReleasableAsync(ICloudStateStore store, RootRegistration root, MirrorPulseRoutedItem route,
        MirrorPulseNamespacePermissionObject facts, CloudItemSnapshot before, Guid itemId, CancellationToken token)
    {
        Stage = before.SynchronizationState != CloudSynchronizationState.InSync
            ? AvailabilityStage.Synchronization : AvailabilityStage.ModifiedBytes;
        if (!Clean(before)) throw new InvalidOperationException("The file contains unconfirmed local changes.");
        bool Matches(string? path) => path is not null && (SamePath(path, facts.RelativePath) || SamePath(path, route.RelativePath));
        Stage = AvailabilityStage.Mutation;
        if (await catalog.AnyIncompleteMutationAsync(mutation =>
        {
            var intent = mutation.Intent;
            return intent.InstanceId == root.InstanceId && (intent.JournalItemId == itemId ||
                intent.UploadBinding?.LocalObject == facts.LocalObject || Matches(intent.RelativePath) || Matches(intent.PreviousRelativePath));
        }, token).ConfigureAwait(false))
            throw new InvalidOperationException("A pending mutation protects this file.");
        Stage = AvailabilityStage.CatalogConflict;
        string? cursor = null;
        do
        {
            var page = await catalog.ReadPendingConflictPageAsync(100, cursor, token).ConfigureAwait(false);
            if (page.Items.Any(row => row.InstanceId == root.InstanceId && Matches(row.RelativePath)))
                throw new InvalidOperationException("A conflict protects this file.");
            cursor = page.NextCursor;
        } while (cursor is not null);

        Stage = AvailabilityStage.OfficialItem;
        await using var transaction = await store.BeginTransactionAsync(token).ConfigureAwait(false);
        var saved = await transaction.Items.GetByItemIdAsync(itemId, token).ConfigureAwait(false);
        if (saved is null || saved.IsTombstone) throw new InvalidOperationException("Missing live file record.");
        Stage = AvailabilityStage.OfficialBinding;
        // Remote births may precede the SDK's first local ID observation. The live
        // handle, registered volume/root/file tuple and retained identity were checked above.
        RequireMatchingFileId(saved.LocalFileId, before.LocalFileId);
        Stage = AvailabilityStage.OfficialPath;
        if (!SamePath(saved.RelativePath, facts.RelativePath)) throw new InvalidOperationException("The file moved.");
        Stage = AvailabilityStage.OfficialRevision;
        if (saved.RemoteId != before.RemoteId ||
            !MirrorPulseJournalContentPolicy.IsAcceptedObservation(before, root, saved.RemoteRevision))
            throw new InvalidOperationException("The file does not have an acknowledged remote revision.");
        Stage = AvailabilityStage.Journal;
        if ((await transaction.Operations.ListByItemIdAsync(itemId, 1, token).ConfigureAwait(false)).Count != 0)
            throw new InvalidOperationException("The file has pending journal entries.");
        Stage = AvailabilityStage.OfficialConflict;
        if ((await transaction.Conflicts.ListAsync(token).ConfigureAwait(false)).Any(row => row.ItemId == itemId || row.ItemId is null))
            throw new InvalidOperationException("The file is protected by a remote conflict.");
        await transaction.RollbackAsync(token).ConfigureAwait(false);
    }

    internal static void RequireMatchingFileId(long? persisted, long? observed)
    {
        if (observed is null || persisted is not null && persisted != observed)
            throw new InvalidOperationException("The local file binding changed.");
    }

    private static bool SamePath(string left, string right) =>
        string.Equals(left.Replace('\\', '/'), right.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
