using System.Runtime.Versioning;
using CfSharp;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp;

[SupportedOSPlatform("windows10.0.26100")]
internal interface IRemovalRecovery
{
    Task RestoreAsync(RemovalPlan plan, Func<Task> register, Action<RegistrationStage> phase, CancellationToken token);
}

/// <summary>Remount runs without the feed or upload pump. A failure leaves the edition suspended.</summary>
[SupportedOSPlatform("windows10.0.26100")]
internal sealed class MirrorPulseRemount(CloudFileSystem fileSystem, MirrorPulseProductCatalog catalog,
    MirrorPulseRootRouter router, MirrorPulseTransferWorkerServices workers)
{
    internal async Task VerifyOriginalsAsync(RemovalPlan plan, CancellationToken token)
    {
        _ = plan.ExpectedTree();
        if (plan.Members.Any(row => row.Released))
            throw new InvalidOperationException("Released placeholders require a separate remote birth recovery.");
        var topology = await catalog.ReadAdapterTopologyAsync(token).ConfigureAwait(false);
        var verifier = new MirrorPulseTransferTargetVerifier(catalog, workers.Stats, workers.Ranges, workers.Directories);
        var anchor = await catalog.ReadNamespaceMemberByBindingAsync(
            new(plan.Root.Volume, plan.Root.FileId, plan.Root.FileId), token).ConfigureAwait(false);
        if (anchor is not { RootId: null, ParentMemberId: null, IsDirectory: true })
            throw new InvalidDataException("The original sync anchor is not registered.");
        var parents = new Dictionary<string, Guid>(StringComparer.Ordinal) { [""] = anchor.MemberId };
        foreach (var row in plan.Members)
        {
            token.ThrowIfCancellationRequested();
            var address = router.Resolve(row.Path, row.Identity);
            var root = router.GetRegistration(address.InstanceId, address.RootKey);
            var route = MirrorPulseTransferRoute.Capture(topology.Instances.Single(instance => instance.InstanceId == address.InstanceId),
                root, workers.ProtocolVersion(address.InstanceId));
            var member = await catalog.ReadNamespaceMemberByBindingAsync(new(plan.Root.Volume, plan.Root.FileId, row.FileId), token)
                .ConfigureAwait(false);
            var location = await catalog.ReadNamespaceMemberLocationAsync(row.MemberId, token).ConfigureAwait(false);
            var identity = await catalog.ReadNamespaceMemberIdentityAsync(row.MemberId, token).ConfigureAwait(false);
            var original = CloudPlaceholderIdentity.Decode(row.Identity);
            if (member is null || member.MemberId != row.MemberId || member.IsDirectory != row.Directory ||
                member.RootId != root.RootId || route.ScopeSha256 != row.ScopeSha256 || location.RelativePath != row.Path ||
                location.ParentMemberId != parents[row.Path[..Math.Max(0, row.Path.LastIndexOf('/'))]] ||
                topology.Roots.Single(r => r.RootId == root.RootId) != root ||
                identity.ItemId != original.ItemId || identity.RemoteId != original.RemoteId)
                throw new InvalidDataException("An original deployment, parent or member changed while disconnected.");
            if (row.Directory) parents.Add(row.Path, row.MemberId);
            if (address.RelativePath.Length == 0)
            {
                if (!row.Directory) throw new InvalidDataException("A deployment root must be a folder.");
                _ = router.ResolveRootEntry(row.Path, row.Identity);
                continue;
            }
            await router.RequireCurrentCallbackAsync(address, row.Identity, token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(original.RemoteRevision)) throw new InvalidDataException("Missing original revision.");
            var remote = row.Directory
                ? await verifier.ReadDirectoryMetadataAsync(route, address.RelativePath, original.RemoteRevision, token).ConfigureAwait(false)
                : await verifier.VerifyFileAsync(route, address.RelativePath, row.Length!.Value, row.Sha256!, original.RemoteRevision,
                    null, token).ConfigureAwait(false);
            if (!MirrorPulsePlaceholderIdentity.IdentifiesBackendObject(root, remote.RemoteId, original))
                throw new IOException("The remote identity changed while the edition was disconnected.");
        }
    }

    internal async Task ProjectAsync(RemovalPlan plan, CancellationToken token)
    {
        var root = await fileSystem.Root.InspectAsync(token).ConfigureAwait(false);
        if (root.LocalBinding != new CloudLocalFileBinding(plan.Root.Volume, plan.Root.FileId, plan.Root.FileId))
            throw new InvalidDataException("The sync directory was replaced.");
        foreach (var row in plan.Members)
        {
            token.ThrowIfCancellationRequested();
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
                await item.ConvertToPlaceholderAsync(identity, CloudPlaceholderConversionOptions.CreateBuilder()
                    .WithInSyncState().WithPopulationState(CloudDirectoryPopulationState.Partial).Build(), token).ConfigureAwait(false);
            }
            else
            {
                var request = CreateRequest(plan.Root, row, before.IsPlaceholder);
                var receipt = await ((CloudFile)item).ConfirmUploadedContentAsync(request, token).ConfigureAwait(false);
                if (receipt.Outcome is not (CloudContentConfirmationOutcome.Confirmed or CloudContentConfirmationOutcome.AlreadyConfirmed) ||
                    !receipt.NativeConfirmationVerified || !receipt.DurableProjectionCommitted || receipt.BytesVerified != row.Length)
                    throw new IOException("Windows did not confirm the original content and identity.");
            }
            var after = await item.InspectAsync(token).ConfigureAwait(false);
            if (after.LocalBinding != binding || !after.IsPlaceholder || !after.PlaceholderIdentity.Span.SequenceEqual(row.Identity) ||
                after.SynchronizationState != CloudSynchronizationState.InSync)
                throw new InvalidDataException("Remount did not restore the registered placeholder.");
        }
    }

    internal static CloudContentConfirmationRequest CreateRequest(DetachedMember root, RemovalProjection row, bool replay)
    {
        if (row.Released || row.Directory || row.Length is not >= 0 || row.Sha256 is null)
            throw new InvalidDataException("Content confirmation requires a retained resident file.");
        return new(new(root.Volume, root.FileId, row.FileId), CloudPlaceholderIdentity.Decode(row.Identity),
            row.Length.Value, Convert.FromHexString(row.Sha256),
            replay ? CloudContentPreparation.None : CloudContentPreparation.ConvertRegularFile, []);
    }
}
