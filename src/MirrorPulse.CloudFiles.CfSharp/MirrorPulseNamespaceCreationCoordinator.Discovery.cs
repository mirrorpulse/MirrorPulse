using System.Security.Cryptography;
using System.Text;
using CfSharp;
using MirrorPulse.Core.CloudFiles;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp;

public sealed partial class MirrorPulseNamespaceCreationCoordinator
{
    private sealed record Discovery(MirrorPulseNamespacePermissionObject Facts, CloudPlaceholderIdentity? Identity);

    // Called under the instance scheduler and root admission. A path or a notification by itself
    // cannot establish ownership. Retain a no-delete metadata handle through registration.
    internal async ValueTask<bool> TryDiscoverAsync(string path, CloudLocalFileBinding observed,
        MirrorPulseWorkerChangeCommand? create, IMirrorPulseWorkerStatTransport stats, CancellationToken token, bool isDirectory = false, MirrorPulseObservedSave? save = null)
    {
        var route = router.ResolvePath(path);
        var root = router.GetRegistration(route.InstanceId, route.RootKey);
        if (root.State != RootRegistrationState.Active || string.IsNullOrEmpty(route.RelativePath) ||
            create is not null && (create.Kind != MirrorPulseWorkerChangeKind.Create || create.IsDirectory != isDirectory ||
                create.ItemId is null || create.InstanceId != route.InstanceId || create.RootKey != route.RootKey))
            return false;
        CloudItem file = isDirectory ? fileSystem.GetDirectory(path) : fileSystem.GetFile(path);
        if (file.Parent is not { } parent || !isDirectory && MirrorPulseJournalUploadPump.IsActiveWordStage(file.FullPath)) return false;
        var binding = new MirrorPulseLocalFileBinding(observed.VolumeSerialNumber, observed.SyncRootFileId, observed.LocalFileId);
        if (await catalog.ReadNamespaceMemberByBindingAsync(binding, token).ConfigureAwait(false) is not null) return false;
        var remote = await stats.StatAsync(new(route.InstanceId, route.RelativePath, route.RootKey), token).ConfigureAwait(false);
        if (save is null ? !string.IsNullOrEmpty(remote) :
            isDirectory || create is not null || save.Replacement != binding || remote != save.Revision)
            return false;

        return await actor.RunAsync(async stop =>
        {
            var anchor = await parent.InspectAsync(stop).ConfigureAwait(false);
            if (anchor.LocalBinding is not { } b) return false;
            var directory = await catalog.ReadNamespaceMemberByBindingAsync(new(b.VolumeSerialNumber, b.SyncRootFileId, b.LocalFileId), stop).ConfigureAwait(false);
            if (directory is not { IsDirectory: true } || directory.RootId != root.RootId) return false;
            string name = path[(path.LastIndexOf('/') + 1)..];
            if (await catalog.ReadNamespaceMemberChildAsync(directory.MemberId, name, stop).ConfigureAwait(false) is not null ||
                await catalog.ReadNamespaceMemberByBindingAsync(binding, stop).ConfigureAwait(false) is not null) return false;
            await using var lease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(file, router, stop).ConfigureAwait(false);
            var facts = await lease.InspectAsync(stop).ConfigureAwait(false);
            var snapshot = await file.InspectAsync(stop).ConfigureAwait(false);
            if (facts.LocalObject != binding || facts.RelativePath != path || facts.LinkCount != 1 || facts.RootId != root.RootId ||
                facts.IsDirectory != isDirectory || facts.OwnerSid != execution.OwnerSid.Value || !snapshot.Exists || snapshot.IsTombstone ||
                snapshot.IsPlaceholder || snapshot.LocalBinding != observed || snapshot.Attributes is not { } flags ||
                flags.HasFlag(FileAttributes.ReparsePoint) ||
                !isDirectory && flags.HasFlag(FileAttributes.Hidden) && MirrorPulseJournalUploadPump.IsOfficeOwnerFile(path)) return false;
            // A file with explicit permissions needs review. Reject it before
            // associating a journal row, so one such child cannot stall a scan.
            // CreateAdmittedAsync independently repeats this under the birth guard.
            if (!isDirectory)
            {
                await using var parentLease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(parent, router, stop).ConfigureAwait(false);
                var parentFacts = await parentLease.InspectAsync(stop).ConfigureAwait(false);
                if (parentFacts.LocalObject != directory.LocalObject || !parentFacts.IsDirectory ||
                    !MirrorPulseWindowsNamespaceInheritance.MatchesDiscoveredFile(
                        MirrorPulseWindowsNamespaceInheritance.CreateInheritedDacl(parentFacts.Dacl, false), facts.Dacl))
                    return false;
            }
            // Do not start a durable birth while another process has the file
            // exclusively open. A failed conversion would fence the entire root.
            // CfSharp must acquire its own exclusive handle during conversion.
            // Release the sharing probe before entering that protected operation.
            if (!isDirectory)
            {
                using var probe = File.OpenHandle(file.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            }
            long index = lease.ReadOrdinaryFileIndex(isDirectory);
            if (index != MirrorPulseNamespaceBirthIdentityProjection.FileReference(binding.LocalFileId)) return false;
            var operation = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(
                $"discovery/{root.RootId.Value:N}/{directory.MemberId:N}/{binding.VolumeSerialNumber:X16}/{binding.SyncRootFileId:N}/{binding.LocalFileId:N}/{path}")).AsSpan(0, 16));
            CloudPlaceholderIdentity? identity = null;
            await using (var tx = await state.OpenStore.BeginTransactionAsync(stop).ConfigureAwait(false))
            {
                var row = await tx.Items.GetByRelativePathAsync(file.RelativePath, stop).ConfigureAwait(false);
                if (path != file.RelativePath && await tx.Items.GetByRelativePathAsync(path, stop).ConfigureAwait(false) is { } portable &&
                    portable.ItemId != row?.ItemId) return false;
                // A fast rename may publish a local-only, as yet unbound item.
                // The retained handle, not the path, supplies its first file reference.
                bool bind = row is { LocalFileId: null } && create is null && !isDirectory;
                if (bind && row is not null)
                    row = new CloudItemState(row.ItemId, row.RemoteId, row.RelativePath, row.Kind, row.RemoteRevision,
                        index, row.IsTombstone, row.UpdatedAt);
                if (row is not null)
                {
                    if (!MatchesLocalCreation(row, file.RelativePath, index, create?.ItemId, isDirectory)) return false;
                    identity = new(row.ItemId, row.RemoteId, null);
                }
                if (save is not null && row?.ItemId != save.ReplacementItemId) return false;
                if (create is not null)
                {
                    var original = await tx.Operations.GetAsync(create.OperationId, stop).ConfigureAwait(false);
                    if (row is null || original is not { Kind: CloudStateOperationKind.Create } ||
                        original.ItemId != row.ItemId || original.Sequence != create.Sequence) return false;
                }
                if (bind)
                {
                    await tx.Items.UpsertAsync(row!, stop).ConfigureAwait(false);
                    await tx.CommitAsync(stop).ConfigureAwait(false);
                }
                else await tx.RollbackAsync(stop).ConfigureAwait(false);
            }
            var result = await CreateAdmittedAsync(operation, directory.MemberId, name, isDirectory,
                MirrorPulseNamespaceBirthOrigin.LocalDiscovery, null, null, false, stop, new(facts, identity)).ConfigureAwait(false);
            if (result.Member?.LocalObject != binding) return false;
            var review = MirrorPulseFullRescanPolicy.CreateBlock(route, path, MirrorPulseLocalOperationBlockReason.NamespaceIdentityReviewRequired);
            await catalog.ClearBlockedLocalOperationAsync(review.OperationId, stop).ConfigureAwait(false);
            return true;
        }, token).ConfigureAwait(false);
    }

    internal static bool MatchesLocalCreation(CloudItemState row, string path, long index, Guid? expected, bool isDirectory = false) =>
        row.Kind == (isDirectory ? CloudItemKind.Directory : CloudItemKind.File) && !row.IsTombstone && row.ItemId != Guid.Empty && row.RemoteRevision is null &&
        row.RemoteId == "local:" + row.ItemId.ToString("N") && row.RelativePath == path &&
        index != 0 && row.LocalFileId == index && (expected is null || row.ItemId == expected);

    private async Task VerifyLocalProjectionAsync(CloudItem item, Discovery discovery, MirrorPulseNamespaceBirthPlan plan, CancellationToken token)
    {
        await using var tx = await state.OpenStore.BeginTransactionAsync(token).ConfigureAwait(false);
        var row = await tx.Items.GetByRelativePathAsync(item.RelativePath, token).ConfigureAwait(false);
        if (row is null || row.RemoteId != plan.RemoteId || !MatchesLocalCreation(row, item.RelativePath,
            MirrorPulseNamespaceBirthIdentityProjection.FileReference(discovery.Facts.LocalObject.LocalFileId), plan.ItemId, discovery.Facts.IsDirectory))
            throw new InvalidDataException("Local creation changed before registration.");
        await tx.RollbackAsync(token).ConfigureAwait(false);
    }

    private async Task ConvertDiscoveredFileAsync(CloudItem item, Discovery discovery,
        MirrorPulseNamespaceBirthConversionPreparation conversion, MirrorPulseNamespaceBirthPlan plan, CancellationToken token)
    {
        if (conversion.LocalObject != discovery.Facts.LocalObject || conversion.BirthDacl != discovery.Facts.Dacl)
            throw new InvalidDataException("The discovered object changed before conversion.");
        var identity = new CloudPlaceholderIdentity(plan.ItemId, plan.RemoteId, null);
        var receipt = await MirrorPulseWindowsNamespacePermissionLease.RunProtectedAsync(item, router, conversion.LocalObject, identity,
            async (lease, stop) =>
            {
                var current = await lease.InspectAsync(stop).ConfigureAwait(false);
                if (current.LocalObject != conversion.LocalObject || current.OwnerSid != conversion.OwnerSid ||
                    current.LinkCount != 1 || current.Dacl != conversion.BirthDacl)
                    throw new InvalidDataException("The discovered file must retain its original owner, permissions and binding.");
            }, token).ConfigureAwait(false);
        if (receipt.Outcome != CloudProtectedLocalOperationOutcome.Completed || !receipt.Drained ||
            !receipt.CallbackCompleted || !receipt.NativeIdentityPrepared || !receipt.DurableProjectionCommitted)
            throw new IOException($"Local creation requires conversion recovery ({receipt.Outcome}).");
    }
}
