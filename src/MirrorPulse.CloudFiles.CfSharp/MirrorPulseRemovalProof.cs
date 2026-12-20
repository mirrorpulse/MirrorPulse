using System.Runtime.Versioning;
using System.Security.Cryptography;
using CfSharp;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp;

internal interface IRemovalPreparation
{
    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask PrepareRemovalAsync(string digest, bool releaseOnline, Action<RemovalPlan> commit, Action<RegistrationStage> phase,
        CancellationToken token);
}

/// <summary>Builds the expected ordinary tree under drained namespace and ordered instance admission.</summary>
[SupportedOSPlatform("windows10.0.26100")]
internal sealed class MirrorPulseRemovalProof(CloudFileSystem fileSystem, MirrorPulseProductCatalog catalog,
    MirrorPulseRootRouter router, ICloudStateStore store, MirrorPulseTransferWorkerServices workers,
    MirrorPulseFileAvailability availability, Func<InstanceId, bool> mayDispatch)
{
    internal async Task<RemovalPlan> VerifyAsync(IReadOnlyList<MirrorPulseRemovalInventory.Entry> entries,
        bool releaseOnline, Action<RegistrationStage> phase, CancellationToken token)
    {
        var rootSnapshot = await fileSystem.Root.InspectAsync(token).ConfigureAwait(false);
        if (rootSnapshot.LocalBinding is not { } anchor || anchor.LocalFileId != anchor.SyncRootFileId)
            throw new InvalidDataException("The sync root has no stable native binding.");
        var originalRoot = new DetachedMember("", anchor.VolumeSerialNumber, anchor.LocalFileId, true, null);
        var projections = new List<RemovalProjection>();
        var topology = await catalog.ReadAdapterTopologyAsync(token).ConfigureAwait(false);
        var verifier = new MirrorPulseTransferTargetVerifier(catalog, workers.Stats, workers.Ranges, workers.Directories);
        foreach (var entry in entries)
        {
            phase(RegistrationStage.CheckMembership);
            token.ThrowIfCancellationRequested();
            if (entry.Binding.SyncRootFileId != anchor.LocalFileId || entry.Binding.VolumeSerialNumber != anchor.VolumeSerialNumber)
                throw new InvalidDataException("A removal candidate changed roots.");
            CloudItem file = entry.Directory ? fileSystem.GetDirectory(entry.Path) : fileSystem.GetFile(entry.Path);
            await using var lease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(file, router, token).ConfigureAwait(false);
            var facts = await lease.InspectAsync(token).ConfigureAwait(false);
            var snapshot = await file.InspectAsync(token).ConfigureAwait(false);
            if (facts.LocalObject != entry.Binding || facts.RelativePath != entry.Path || facts.LinkCount != 1 ||
                snapshot.IsTombstone || !snapshot.IsPlaceholder || snapshot.ItemId is not Guid item || item == Guid.Empty ||
                snapshot.Length != entry.Length || snapshot.LastWriteTime != entry.LastWriteTime ||
                snapshot.ContentAvailability.ToString() != entry.Availability || snapshot.RemoteRevision != entry.Revision ||
                snapshot.PlaceholderIdentity.IsEmpty ||
                Convert.ToHexString(SHA256.HashData(snapshot.PlaceholderIdentity.Span)) != entry.IdentitySha256)
                throw new InvalidDataException("The file changed after removal preview.");
            var address = router.Resolve(file.FullPath, snapshot.PlaceholderIdentity.Span);
            var root = router.GetRegistration(address.InstanceId, address.RootKey);
            if (facts.RootId != root.RootId || !mayDispatch(address.InstanceId) ||
                topology.Roots.Single(candidate => candidate.RootId == root.RootId) != root)
                throw new InvalidOperationException("The deployed root is unavailable.");
            var route = MirrorPulseTransferRoute.Capture(topology.Instances.Single(instance => instance.InstanceId == address.InstanceId),
                root, workers.ProtocolVersion(address.InstanceId));
            var identity = await catalog.ReadNamespaceMemberIdentityAsync(entry.MemberId, token).ConfigureAwait(false);
            if (identity.ItemId != item || identity.RemoteId != snapshot.RemoteId)
                throw new InvalidDataException("The retained member identity changed.");
            await router.RequireCurrentCallbackAsync(address, snapshot.PlaceholderIdentity, token).ConfigureAwait(false);
            var projection = new RemovalProjection(entry.Path, entry.MemberId, entry.Binding.LocalFileId, entry.Directory,
                snapshot.PlaceholderIdentity.ToArray(), route.ScopeSha256, entry.Length, null, false);
            if (entry.Directory)
            {
                if (address.RelativePath.Length > 0)
                {
                    if (string.IsNullOrWhiteSpace(entry.Revision)) throw new InvalidDataException("Missing directory revision.");
                    var remote = await verifier.ReadDirectoryMetadataAsync(route, address.RelativePath, entry.Revision, token).ConfigureAwait(false);
                    if (!MirrorPulseJournalContentPolicy.IsAcceptedDirectoryObservation(snapshot, root, remote.RemoteId))
                        throw new IOException("The directory no longer identifies its original remote object.");
                }
                projections.Add(projection);
                continue;
            }
            if (entry.Length is not long length || string.IsNullOrWhiteSpace(entry.Revision))
                throw new InvalidDataException("Missing file length or revision.");
            phase(RegistrationStage.CheckRevision);
            await availability.RequireReleasableAsync(store, root, address, facts, snapshot, item, token).ConfigureAwait(false);
            phase(RegistrationStage.CheckRemote);
            var proof = await verifier.ReadStableFileAsync(route, address.RelativePath, length, entry.Revision, null, token).ConfigureAwait(false);
            if (!MirrorPulsePlaceholderIdentity.IdentifiesBackendObject(root, proof.Entry.RemoteId,
                CloudPlaceholderIdentity.Decode(snapshot.PlaceholderIdentity.Span)))
                throw new IOException("The remote path no longer names the original object.");
            bool release = releaseOnline && snapshot.ContentAvailability == CloudContentAvailability.OnlineOnly;
            if (release)
            {
                if (snapshot.OnDiskDataSize != 0 || entry.ParentId is not { } parentId)
                    throw new InvalidDataException("Only files with no resident content can be released.");
                var member = await catalog.ReadNamespaceMemberAsync(entry.MemberId, token).ConfigureAwait(false)
                    ?? throw new InvalidDataException("The original online member is missing.");
                var protection = await MirrorPulseNamespaceProtectionProofReader.ReadMemberAsync(catalog, member, token).ConfigureAwait(false);
                if (protection.OwnerSid != facts.OwnerSid || protection.RelativePath != entry.Path)
                    throw new InvalidDataException("The online member's retained permission evidence changed.");
                projections.Add(projection with
                {
                    Sha256 = proof.Sha256,
                    Released = true,
                    Release = new(Guid.NewGuid(), Guid.NewGuid(), parentId, facts.OwnerSid, protection.RoleSid, DateTimeOffset.UtcNow)
                });
                continue;
            }
            projections.Add(projection with { Sha256 = proof.Sha256 });
            if (snapshot.ContentAvailability != CloudContentAvailability.FullyAvailable)
                throw new InvalidOperationException("Retained files must first be fully hydrated.");
            phase(RegistrationStage.CheckResident);
            await using var data = MirrorPulseTransferSourceDataLease.Open(file.FullPath);
            data.RequireBinding(entry.Binding);
            await data.VerifyAsync(length, proof.Sha256, token).ConfigureAwait(false);
            data.RequireBinding(entry.Binding);
        }
        return new(originalRoot, projections.ToArray());
    }
}
