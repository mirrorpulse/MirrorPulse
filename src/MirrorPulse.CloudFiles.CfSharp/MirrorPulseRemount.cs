using System.Runtime.Versioning;
using CfSharp;
using MirrorPulse.Core.CloudFiles;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp;

[SupportedOSPlatform("windows10.0.26100")]
internal interface IRemovalRecovery
{
    Task RestoreAsync(RemovalCheckpoint checkpoint, RemovalPlan plan, Func<Task> register, Action<RegistrationStage> phase, CancellationToken token);
}

/// <summary>Remount runs without the feed or upload pump. A failure leaves the edition suspended.</summary>
[SupportedOSPlatform("windows10.0.26100")]
internal sealed partial class MirrorPulseRemount(CloudFileSystem fileSystem, MirrorPulseProductCatalog catalog,
    MirrorPulseRootRouter router, MirrorPulseTransferWorkerServices workers)
{
    internal async Task<IReadOnlyDictionary<string, OnlineRestore>> VerifyOriginalsAsync(RemovalCheckpoint checkpoint,
        RemovalPlan plan, CancellationToken token)
    {
        _ = plan.ExpectedTree();
        var releases = new Dictionary<string, OnlineRestore>(StringComparer.Ordinal);
        var topology = await catalog.ReadAdapterTopologyAsync(token).ConfigureAwait(false);
        var verifier = new MirrorPulseTransferTargetVerifier(catalog, workers.Stats, workers.Ranges, workers.Directories);
        var anchor = await catalog.ReadNamespaceMemberByBindingAsync(
            new(plan.Root.Volume, plan.Root.FileId, plan.Root.FileId), token).ConfigureAwait(false);
        if (anchor is not { RootId: null, ParentMemberId: null, IsDirectory: true })
            throw new InvalidDataException("The original sync anchor is not registered.");
        var parents = new Dictionary<string, Guid>(StringComparer.Ordinal) { [""] = anchor.MemberId };
        var directories = new Dictionary<string, (MirrorPulseTransferRoute Route, string RelativePath)>(StringComparer.Ordinal);
        var entries = new List<(string Parent, MirrorPulseWorkerDirectoryEntry Entry)>();
        foreach (var row in plan.Members)
        {
            token.ThrowIfCancellationRequested();
            var address = router.Resolve(row.Path, row.Identity);
            var root = router.GetRegistration(address.InstanceId, address.RootKey);
            var route = MirrorPulseTransferRoute.Capture(topology.Instances.Single(instance => instance.InstanceId == address.InstanceId),
                root, workers.ProtocolVersion(address.InstanceId));
            var member = await catalog.ReadNamespaceMemberByBindingAsync(new(plan.Root.Volume, plan.Root.FileId, row.FileId), token)
                .ConfigureAwait(false);
            var prior = row.Release is { } known
                ? await catalog.ReadNamespaceRetirementAsync(known.RetirementId, token).ConfigureAwait(false) : null;
            var location = prior is null
                ? await catalog.ReadNamespaceMemberLocationAsync(row.MemberId, token).ConfigureAwait(false) : null;
            var identity = await catalog.ReadNamespaceMemberIdentityAsync(row.MemberId, token).ConfigureAwait(false);
            var original = CloudPlaceholderIdentity.Decode(row.Identity);
            string parent = row.Path[..Math.Max(0, row.Path.LastIndexOf('/'))];
            Guid parentId = parents[parent];
            if (member is null || member.MemberId != row.MemberId || member.IsDirectory != row.Directory ||
                member.RootId != root.RootId || route.ScopeSha256 != row.ScopeSha256 ||
                location is not null && (location.RelativePath != row.Path || location.ParentMemberId != parentId) ||
                topology.Roots.Single(r => r.RootId == root.RootId) != root ||
                identity.ItemId != original.ItemId || identity.RemoteId != original.RemoteId)
                throw new InvalidDataException("An original deployment, parent or member changed while disconnected.");
            if (row.Directory)
            {
                parents.Add(row.Path, row.MemberId);
                directories.Add(row.Path, (route, address.RelativePath));
            }
            if (address.RelativePath.Length == 0)
            {
                if (!row.Directory) throw new InvalidDataException("A deployment root must be a folder.");
                _ = router.ResolveRootEntry(row.Path, row.Identity);
                continue;
            }
            if (prior is null) await router.RequireCurrentCallbackAsync(address, row.Identity, token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(original.RemoteRevision)) throw new InvalidDataException("Missing original revision.");
            var remote = row.Directory
                ? await verifier.ReadDirectoryMetadataAsync(route, address.RelativePath, original.RemoteRevision, token).ConfigureAwait(false)
                : await verifier.VerifyFileAsync(route, address.RelativePath, row.Length!.Value, row.Sha256!, original.RemoteRevision,
                    null, token).ConfigureAwait(false);
            if (!MirrorPulsePlaceholderIdentity.IdentifiesBackendObject(root, remote.RemoteId, original))
                throw new IOException("The remote identity changed while the edition was disconnected.");
            entries.Add((parent, remote));
            if (row.Release is { } release)
            {
                if (release.ParentMemberId != parentId || member.OwnerSid != release.OwnerSid)
                    throw new InvalidDataException("The released file's original owner or parent changed.");
                var intent = new MirrorPulseNamespaceRetirementIntent(4, release.RetirementId, row.MemberId, root.RootId,
                    member.LocalObject, row.Path, false, release.OwnerSid, release.RoleSid, release.ConfirmedAt)
                {
                    ReleasedPlaceholder = new(checkpoint.OperationId, checkpoint.PlanSha256, release.PublicationId,
                        parentId, route.InstanceId, route.RootKey, original.ItemId, original.RemoteId, original.RemoteRevision)
                };
                if (prior is not null && prior.Intent != intent)
                    throw new InvalidDataException("The local release cannot borrow another plan.");
                releases.Add(row.Path, new(row, intent, root, remote.RemoteId, original));
            }
        }
        var children = entries.ToLookup(entry => entry.Parent, entry => entry.Entry, StringComparer.Ordinal);
        foreach (var (path, directory) in directories)
        {
            await verifier.RequireDirectoryInventoryAsync(directory.Route, directory.RelativePath,
                children[path].ToArray(), token).ConfigureAwait(false);
        }
        return releases;
    }

    // Registration can survive a crash partway through conversion. Enumerate
    // local entries only, and never descend into an unexpected directory.
    internal async Task VerifyLocalTreeAsync(RemovalPlan plan, IReadOnlyDictionary<string, OnlineRestore> releases,
        bool projected, CancellationToken token)
    {
        var root = await fileSystem.Root.InspectAsync(token).ConfigureAwait(false);
        if (root.LocalBinding != new CloudLocalFileBinding(plan.Root.Volume, plan.Root.FileId, plan.Root.FileId))
            throw new InvalidDataException("The sync directory was replaced.");
        var remaining = plan.Members.ToDictionary(row => row.Path, StringComparer.Ordinal);
        var pending = new Queue<CloudDirectory>();
        pending.Enqueue(fileSystem.Root);
        while (pending.TryDequeue(out var folder))
        {
            await using var guard = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(folder, router, token).ConfigureAwait(false);
            await foreach (var child in folder.EnumerateLocalChildrenAsync(cancellationToken: token).ConfigureAwait(false))
            {
                string name = child.RelativePath.Replace('\\', '/');
                if (!remaining.Remove(name, out var row) || row.Directory != (child.Kind == CloudItemKind.Directory))
                    throw new InvalidDataException("An unexpected member requires review before reconnecting.");
                await using var lease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(child, router, token).ConfigureAwait(false);
                var facts = await lease.InspectAsync(token).ConfigureAwait(false);
                var snapshot = await child.InspectAsync(token).ConfigureAwait(false);
                if (releases.TryGetValue(row.Path, out var online))
                {
                    await RequireOnlineMemberAsync(online, folder, facts, snapshot, projected, token).ConfigureAwait(false);
                    continue;
                }
                var binding = new MirrorPulseLocalFileBinding(plan.Root.Volume, plan.Root.FileId, row.FileId);
                if (facts.LinkCount != 1 || facts.RelativePath != row.Path || facts.LocalObject != binding ||
                    !snapshot.Exists || snapshot.IsTombstone || snapshot.Kind != child.Kind ||
                    snapshot.LocalBinding != new CloudLocalFileBinding(plan.Root.Volume, plan.Root.FileId, row.FileId) ||
                    snapshot.Attributes is not { } attributes ||
                    !snapshot.IsPlaceholder && (projected || attributes.HasFlag(FileAttributes.ReparsePoint)) ||
                    snapshot.IsPlaceholder && (!snapshot.PlaceholderIdentity.Span.SequenceEqual(row.Identity) ||
                        snapshot.SynchronizationState != CloudSynchronizationState.InSync ||
                        !row.Directory && snapshot.ContentAvailability != CloudContentAvailability.FullyAvailable))
                    throw new InvalidDataException("The local member requires review before reconnecting.");
                if (row.Directory)
                {
                    pending.Enqueue(fileSystem.GetDirectory(name));
                    continue;
                }
                await using var data = MirrorPulseTransferSourceDataLease.Open(child.FullPath);
                data.RequireBinding(binding);
                await data.VerifyAsync(row.Length!.Value, row.Sha256!, token).ConfigureAwait(false);
                data.RequireBinding(binding);
            }
        }
        if (remaining.Values.Any(row => projected || !row.Released))
            throw new InvalidDataException("A retained member is missing.");
    }

    internal async Task ProjectAsync(RemovalPlan plan, IReadOnlyDictionary<string, OnlineRestore> releases,
        Action<RegistrationStage> phase, CancellationToken token)
    {
        phase(RegistrationStage.InspectRetainedTree);
        await VerifyLocalTreeAsync(plan, releases, false, token).ConfigureAwait(false);
        foreach (var row in plan.Members.Where(row => !row.Released))
        {
            token.ThrowIfCancellationRequested();
            phase(RegistrationStage.Project);
            CloudItem item = row.Directory ? fileSystem.GetDirectory(row.Path) : fileSystem.GetFile(row.Path);
            await using var lease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(item, router, token).ConfigureAwait(false);
            var facts = await lease.InspectAsync(token).ConfigureAwait(false);
            var before = await item.InspectAsync(token).ConfigureAwait(false);
            var binding = new CloudLocalFileBinding(plan.Root.Volume, plan.Root.FileId, row.FileId);
            var identity = CloudPlaceholderIdentity.Decode(row.Identity);
            if (facts.LinkCount != 1 || facts.RelativePath != row.Path ||
                facts.LocalObject != new MirrorPulseLocalFileBinding(plan.Root.Volume, plan.Root.FileId, row.FileId) ||
                before.LocalBinding != binding || before.IsTombstone ||
                before.IsPlaceholder && !before.PlaceholderIdentity.Span.SequenceEqual(row.Identity))
                throw new InvalidDataException("A local member changed during remount.");
            if (row.Directory)
            {
                phase(RegistrationStage.ConvertDirectory);
                if (!before.IsPlaceholder)
                    await item.ConvertToPlaceholderAsync(identity, CloudPlaceholderConversionOptions.CreateBuilder()
                        .WithInSyncState().WithPopulationState(CloudDirectoryPopulationState.Partial).Build(), token).ConfigureAwait(false);
            }
            else
            {
                phase(RegistrationStage.ConfirmFile);
                var request = CreateRequest(plan.Root, row, before.IsPlaceholder);
                var receipt = await ((CloudFile)item).ConfirmUploadedContentAsync(request, token).ConfigureAwait(false);
                if (receipt.Outcome is not (CloudContentConfirmationOutcome.Confirmed or CloudContentConfirmationOutcome.AlreadyConfirmed) ||
                    !receipt.NativeConfirmationVerified || !receipt.DurableProjectionCommitted ||
                    !HasCompleteProof(request.ExpectedLength, receipt.NativeIdentityPrepared, receipt.BytesVerified))
                {
                    phase(receipt.Outcome switch
                    {
                        CloudContentConfirmationOutcome.Busy => RegistrationStage.FileBusy,
                        CloudContentConfirmationOutcome.IdentityMismatch or CloudContentConfirmationOutcome.LocalObjectMismatch =>
                            RegistrationStage.FileIdentityChanged,
                        CloudContentConfirmationOutcome.ContentMismatch => RegistrationStage.FileContentChanged,
                        CloudContentConfirmationOutcome.NotFullyLocal => RegistrationStage.FileUnavailable,
                        _ when receipt.NativeConfirmationVerified && !receipt.DurableProjectionCommitted => RegistrationStage.FileProjectionFailed,
                        _ when receipt.NativeConfirmationVerified => RegistrationStage.FileProofIncomplete,
                        _ => RegistrationStage.ConfirmFile
                    });
                    throw new IOException("Windows did not confirm the original content and identity.");
                }
            }
            phase(RegistrationStage.ReadBackMember);
            var after = await item.InspectAsync(token).ConfigureAwait(false);
            if (after.LocalBinding != binding || !after.IsPlaceholder || !after.PlaceholderIdentity.Span.SequenceEqual(row.Identity) ||
                after.SynchronizationState != CloudSynchronizationState.InSync)
                throw new InvalidDataException("Remount did not restore the registered placeholder.");
        }
    }

    internal async Task CompleteDirectoriesAsync(RemovalPlan plan, CancellationToken token)
    {
        // Only called after both the projected tree and the current complete remote
        // inventories have been checked. Complete leaves first so a parent does not
        // advertise a finished tree while one of its original children is unfinished.
        foreach (var row in plan.Members.Reverse().Where(row => row.Directory))
        {
            token.ThrowIfCancellationRequested();
            var directory = fileSystem.GetDirectory(row.Path);
            await using var lease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(directory, router, token).ConfigureAwait(false);
            var facts = await lease.InspectAsync(token).ConfigureAwait(false);
            var binding = new CloudLocalFileBinding(plan.Root.Volume, plan.Root.FileId, row.FileId);
            if (facts.LinkCount != 1 || facts.RelativePath != row.Path ||
                facts.LocalObject != new MirrorPulseLocalFileBinding(plan.Root.Volume, plan.Root.FileId, row.FileId))
                throw new InvalidDataException("A directory changed before its restored inventory could be completed.");
            var before = await directory.InspectAsync(token).ConfigureAwait(false);
            RequireOriginalDirectory(row, binding, before);
            await directory.UpdatePlaceholderAsync(CloudPlaceholderPatch.CreateBuilder()
                .WithInSyncVerification().WithPopulationState(CloudDirectoryPopulationState.Complete).Build(), token).ConfigureAwait(false);
            var after = await directory.InspectAsync(token).ConfigureAwait(false);
            RequireOriginalDirectory(row, binding, after);
            if (HasPartialPopulation(after))
                throw new InvalidDataException("Windows did not confirm the complete restored directory.");
        }

        static bool HasPartialPopulation(CloudItemSnapshot snapshot) =>
            (snapshot.PlaceholderState & (CloudPlaceholderState.Partial | CloudPlaceholderState.PartiallyOnDisk)) != 0;

        static void RequireOriginalDirectory(RemovalProjection row, CloudLocalFileBinding binding, CloudItemSnapshot snapshot)
        {
            if (snapshot.Kind != CloudItemKind.Directory || !snapshot.Exists || !snapshot.IsPlaceholder ||
                snapshot.IsTombstone || snapshot.LocalBinding != binding ||
                !snapshot.PlaceholderIdentity.Span.SequenceEqual(row.Identity) ||
                snapshot.SynchronizationState != CloudSynchronizationState.InSync)
                throw new InvalidDataException("The completed directory must retain its original native binding and provider identity.");
        }
    }

    // CfSharp counts the complete hash pass before preparation and another after
    // changing identity. A replay with the original identity needs just one pass.
    internal static bool HasCompleteProof(long length, bool prepared, long verified)
        => length >= 0 && verified >= length && verified - length == (prepared ? length : 0);

    internal static CloudContentConfirmationRequest CreateRequest(DetachedMember root, RemovalProjection row, bool replay)
    {
        if (row.Released || row.Directory || row.Length is not >= 0 || row.Sha256 is null)
            throw new InvalidDataException("Content confirmation requires a retained resident file.");
        return new(new(root.Volume, root.FileId, row.FileId), CloudPlaceholderIdentity.Decode(row.Identity),
            row.Length.Value, Convert.FromHexString(row.Sha256),
            replay ? CloudContentPreparation.None : CloudContentPreparation.ConvertRegularFile, []);
    }
}
