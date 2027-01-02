using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using CfSharp;
using MirrorPulse.Core.CloudFiles;
using MirrorPulse.Core.Conflicts;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp;

/// <summary>Reconciles materialized files using public CfSharp enumeration, inspection and coordination.</summary>
[SupportedOSPlatform("windows10.0.16299")]
public sealed class MirrorPulseFullRescanPolicy(CloudFileSystem fileSystem, CloudLocalChangeFeed feed,
    MirrorPulseCfSharpStateSession state, MirrorPulseRootRouter router, MirrorPulseProductCatalog catalog,
    IMirrorPulseWorkerUploadTransport uploads, IMirrorPulseWorkerStatTransport stats,
    Func<InstanceId, bool> mayDispatch, IMirrorPulseWorkerMutationTransport? mutations = null,
    IMirrorPulseWorkerRangeTransport? ranges = null, IMirrorPulseWorkerDirectoryPageSource? directories = null,
    MirrorPulseConflictCenter? conflicts = null, MirrorPulseConflictNotificationBridge? notifications = null,
    MirrorPulseInstanceScheduler? scheduler = null, MirrorPulseNamespaceActor? namespaceActor = null,
    MirrorPulseNamespaceExecutionSession? namespaceExecution = null,
    MirrorPulseNamespaceWorkAdmission? namespaceWork = null)
{
    internal Action<MirrorPulseMutationIntent>? AcceptanceCheckpoint { get; set; }
    internal Action<string>? PinnedFileObserved { get; init; }
    internal Action<CloudFile, CloudItemSnapshot>? ResidentFileObserved { get; init; }

    private readonly MirrorPulseNamespaceObservationReview? _review = namespaceExecution is not null && namespaceActor is not null
        ? new(fileSystem, catalog, router, namespaceExecution, namespaceActor) : null;
    private readonly MirrorPulseMutationExecutor _executor = new(catalog);
    private readonly MirrorPulseMutationReadback _readback = new(stats, ranges, directories);
    private readonly MirrorPulseNamespaceContentConfirmation _contentConfirmation = new(catalog, router, namespaceActor, namespaceExecution);

    public async ValueTask<int> ReconcileAsync(CancellationToken cancellationToken)
    {
        var registrations = router.Registrations;
        int count = scheduler is null
            ? await ReconcileInstanceAsync(null, cancellationToken).ConfigureAwait(false)
            : await RunInstancesAsync(registrations.Select(root => root.InstanceId),
                (instance, token) => ReconcileInstanceAsync(instance, token), cancellationToken).ConfigureAwait(false);
        if (!ReferenceEquals(registrations, router.Registrations))
            throw new IOException("Root registrations changed during reconciliation.");
        return count;
    }

    // Keep the feed acknowledgement global. Only independent instances may scan
    // concurrently, and a failed or cancelled worker must drain before returning.
    internal static async ValueTask<int> RunInstancesAsync(IEnumerable<InstanceId> instances,
        Func<InstanceId, CancellationToken, ValueTask<int>> scan, CancellationToken cancellationToken)
    {
        int count = 0;
        var options = new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = cancellationToken };
        await Parallel.ForEachAsync(instances.Distinct(), options, async (instance, token) =>
        {
            int completed = await scan(instance, token).ConfigureAwait(false);
            Interlocked.Add(ref count, completed);
        }).ConfigureAwait(false);
        return count;
    }

    private async ValueTask<int> ReconcileInstanceAsync(InstanceId? instance, CancellationToken cancellationToken)
    {
        var leases = new List<MirrorPulseNamespaceWorkAdmission.WorkLease>();
        var admitted = new HashSet<RootId>();
        try
        {
            var pending = (await catalog.ReadNamespaceDispatchFencedRootsAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
            foreach (var root in router.Registrations.Where(root => instance is null || root.InstanceId == instance))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (root.State != RootRegistrationState.Active || !mayDispatch(root.InstanceId) || pending.Contains(root.RootId))
                    continue;
                if (namespaceWork is not null)
                {
                    if (!namespaceWork.TryEnter([root.RootId], out var lease)) continue;
                    leases.Add(lease!);
                }
                admitted.Add(root.RootId);
            }
            if (instance is not { } active || admitted.Count == 0)
                return await ReconcileCoreAsync(admitted, cancellationToken, scope: instance).ConfigureAwait(false);
            return await scheduler!.RunAsync(active, token => ReconcileCoreAsync(admitted, token, scope: active),
                cancellationToken).ConfigureAwait(false);
        }
        finally { foreach (var lease in leases) lease.Dispose(); }
    }

    // Caller holds both the instance scheduler and namespace admission. Single-path
    // discovery must never infer absence of siblings or replace an accepted revision.
    internal ValueTask<int> DiscoverNewFileAsync(RootId root, string path, CancellationToken token) =>
        ReconcileCoreAsync([root], token, path);

    internal ValueTask<int> PublishObservedSaveAsync(RootId root, string path, MirrorPulseObservedSave save, CancellationToken token) =>
        ReconcileCoreAsync([root], token, path, save);

    // Single-path discovery excludes existing placeholders and incomplete uploads.
    // A retry after remote acceptance may only finish the original local confirmation.
    internal async ValueTask ResumeAcceptedFileAsync(RootId rootId, CloudFile file, string revision,
        string? expectedRevision, CancellationToken token)
    {
        var route = router.ResolvePath(file.RelativePath);
        var root = router.GetRegistration(route.InstanceId, route.RootKey);
        if (root.RootId != rootId || root.State != RootRegistrationState.Active || !mayDispatch(route.InstanceId) ||
            (await catalog.ReadNamespaceDispatchFencedRootsAsync(token).ConfigureAwait(false)).Contains(rootId)) return;
        var matches = (await catalog.ReadIncompleteMutationsAsync(token).ConfigureAwait(false))
            .Where(r => r.Intent.InstanceId == route.InstanceId && r.Intent.RootKey == route.RootKey &&
                r.Intent.RelativePath == route.RelativePath).Take(2).ToArray();
        if (matches is not [var record] || record.State != MirrorPulseMutationState.RemoteAccepted ||
            record.AcceptedRevision != revision || record.Intent.ExpectedRevision != expectedRevision ||
            record.Intent.Origin != MirrorPulseMutationOrigin.Rescan || record.Intent.Kind != MirrorPulseWorkerChangeKind.ContentUpdate ||
            await catalog.ReadContentAcceptanceProofAsync(record.Intent.OperationId, token).ConfigureAwait(false) is not { } proof) return;

        var remote = await FindRemoteAsync(route, token).ConfigureAwait(false);
        var identity = new CloudPlaceholderIdentity(proof.AcceptedItemId, proof.RemoteId, revision);
        if (remote.RemoteRevision != revision || remote.ItemKind != "File" || remote.Length != proof.Length ||
            !MirrorPulsePlaceholderIdentity.IdentifiesBackendObject(root, remote.RemoteId, identity)) return;
        await router.RequireCurrentCallbackAsync(route, identity.Encode(), token).ConfigureAwait(false);
        await _executor.ReconcileAsync(record, _readback.VerifyAsync, async (accepted, ct) =>
        {
            if (accepted != revision) throw new MirrorPulseMutationAmbiguousException();
            var receipt = await _contentConfirmation.ConfirmAsync(file, proof, ct).ConfigureAwait(false);
            if (!receipt.MayAcknowledge)
                throw new MirrorPulseMutationAmbiguousException($"Local confirmation still pending ({receipt.Outcome}).");
        }, token).ConfigureAwait(false);
    }

    private async ValueTask<int> ReconcileCoreAsync(HashSet<RootId> admitted, CancellationToken cancellationToken,
        string? newFile = null, MirrorPulseObservedSave? save = null, InstanceId? scope = null)
    {
        if (!feed.IsStarted) throw new InvalidOperationException("Full rescan requires the authoritative local change feed.");
        HashSet<RootId> pendingRoots = (await catalog.ReadNamespaceDispatchFencedRootsAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
        var observations = new Dictionary<string, (CloudItem Item, CloudItemSnapshot Snapshot)>(StringComparer.OrdinalIgnoreCase);
        var enabled = router.Registrations.Where(root => root.State == RootRegistrationState.Active && mayDispatch(root.InstanceId) &&
            !pendingRoots.Contains(root.RootId) && admitted.Contains(root.RootId)).ToArray();
        if (newFile is null)
        {
            foreach (RootRegistration root in router.Registrations.Where(root =>
                (scope is null || root.InstanceId == scope) && !enabled.Contains(root)))
                await catalog.RequireRootRescanAsync(root.RootId, cancellationToken).ConfigureAwait(false);
            if (enabled.Length == 0) return 0;
        }
        // Complete discovery before any missing-path decision. Nonrecursive public enumeration
        // lets each materialized directory failure abort the scan rather than silently skip a subtree.
        if (newFile is not null)
        {
            if (enabled.Length != 1) return 0;
            CloudFile file = fileSystem.GetFile(newFile);
            var snapshot = await file.InspectAsync(cancellationToken).ConfigureAwait(false);
            if (!snapshot.Exists || snapshot.IsPlaceholder && save is null || snapshot.IsTombstone) return 0;
            observations.Add(newFile, (file, snapshot));
        }
        else foreach (RootRegistration root in enabled)
        {
            var pending = new Queue<CloudDirectory>();
            pending.Enqueue(fileSystem.GetDirectory(root.DirectoryName));
            while (pending.TryDequeue(out CloudDirectory? directory))
            {
                await foreach (CloudItem item in directory.EnumerateLocalChildrenAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
                {
                    CloudItemSnapshot snapshot = await item.InspectAsync(cancellationToken).ConfigureAwait(false);
                    if (!snapshot.Exists) throw new IOException("The materialized tree changed during discovery.");
                    observations.Add(NormalizePath(item.RelativePath), (item, snapshot));
                    if (item.Kind == CloudItemKind.Directory && (snapshot.IsPlaceholder ||
                        snapshot.Attributes is { } attributes && !attributes.HasFlag(FileAttributes.ReparsePoint)))
                        pending.Enqueue(fileSystem.GetDirectory(item.RelativePath));
                }
            }
        }
        var known = new List<CloudItemState>();
        var scanStarted = DateTimeOffset.UtcNow;
        HashSet<Guid> replacements = newFile is null && _review is not null
            ? await catalog.ReadReplacementReviewIdsAsync(cancellationToken).ConfigureAwait(false) : [];
        HashSet<Guid> pendingMoves = [];
        HashSet<Guid> ordinaryCandidates = [];
        await using (ICloudStateTransaction transaction = await state.OpenStore.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
        {
            foreach (var root in enabled)
            {
                cancellationToken.ThrowIfCancellationRequested();
                known.AddRange(await transaction.Items.ListSubtreeAsync(root.DirectoryName, cancellationToken).ConfigureAwait(false));
            }
            if (transaction.Operations is ICloudOperationJournalPaging)
                ordinaryCandidates = known.Where(item => !item.IsTombstone && item.Kind == CloudItemKind.File &&
                    !string.IsNullOrWhiteSpace(item.RemoteRevision) && observations.TryGetValue(NormalizePath(item.RelativePath), out var current) &&
                    !current.Snapshot.IsPlaceholder && current.Snapshot.LocalBinding is not null).Select(item => item.ItemId).ToHashSet();
            var candidates = known.Where(item => !item.IsTombstone && item.Kind == CloudItemKind.File && !string.IsNullOrEmpty(item.RemoteRevision) &&
                observations.TryGetValue(NormalizePath(item.RelativePath), out var current) && current.Snapshot is
                { IsPlaceholder: true, SynchronizationState: CloudSynchronizationState.NotInSync } && current.Snapshot.ItemId == item.ItemId)
                .Select(item => item.ItemId).ToHashSet();
            candidates.UnionWith(ordinaryCandidates);
            if (candidates.Count > 0 && transaction.Operations is ICloudOperationJournalPaging journal)
            {
                long through = await journal.GetHighWaterSequenceAsync(cancellationToken).ConfigureAwait(false);
                long after = 0;
                while (after < through && candidates.Count > 0)
                {
                    var page = await journal.ReadPageAsync(after, through, 256, cancellationToken).ConfigureAwait(false);
                    foreach (var row in page.Operations)
                    {
                        if (row.ItemId is { } original && row.Kind is CloudStateOperationKind.Move or CloudStateOperationKind.Delete or CloudStateOperationKind.Create)
                            ordinaryCandidates.Remove(original);
                        if (row.Kind == CloudStateOperationKind.Move && row.ItemId is { } id && candidates.Remove(id))
                            pendingMoves.Add(id);
                    }
                    if (!page.HasMore) break;
                    if (page.LastScannedSequence <= after || page.LastScannedSequence >= through)
                        throw new InvalidDataException("The pending Move journal scan did not advance within its exact boundary.");
                    after = page.LastScannedSequence;
                }
            }
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
        }
        // A retired generation cannot be the upload baseline for a later local object.
        // Missing generations remain visible for review unless an exact receipt settles them.
        var previous = known.Where(item => !item.IsTombstone)
            .ToDictionary(item => NormalizePath(item.RelativePath), StringComparer.OrdinalIgnoreCase);
        var completedDeletions = (await catalog.ReadAcknowledgedSourceDeletionsAsync(
            known.Where(item => item.IsTombstone).Select(item => item.ItemId).ToHashSet(), cancellationToken).ConfigureAwait(false))
            .ToLookup(completed => completed.ItemId);
        IReadOnlyList<MirrorPulseMutationRecord> incomplete = await catalog.ReadIncompleteMutationsAsync(cancellationToken).ConfigureAwait(false);
        var atomicDeletes = new HashSet<Guid>();
        var atomicOperations = await catalog.ReadUnsettledAtomicDirectoryOperationIdsAsync(cancellationToken).ConfigureAwait(false);
        foreach (var record in incomplete)
            if (record.Intent is { Kind: MirrorPulseWorkerChangeKind.Delete, JournalItemId: { } item } &&
                atomicOperations.Contains(record.Intent.OperationId))
                atomicDeletes.Add(item);
        int count = 0;
        var blockedDirectories = new List<string>();
        foreach (var (path, discovered) in observations.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            MirrorPulseRoutedItem route = router.ResolvePath(path);
            if (blockedDirectories.Any(parent => path.StartsWith(parent, StringComparison.OrdinalIgnoreCase))) continue;
            var observation = discovered;
            previous.TryGetValue(path, out CloudItemState? prior);
            if (newFile is not null && (prior?.RemoteRevision is not null ||
                incomplete.Any(row => row.Intent.InstanceId == route.InstanceId && row.Intent.RootKey == route.RootKey &&
                    row.Intent.RelativePath == route.RelativePath))) return 0;
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) && namespaceExecution is not null && namespaceActor is not null &&
                observation.Item is CloudItem file && observation.Snapshot is { IsPlaceholder: false, LocalBinding: { } discoveredBinding } &&
                prior?.RemoteRevision is null && !incomplete.Any(record => record.Intent.InstanceId == route.InstanceId &&
                    record.Intent.RootKey == route.RootKey && record.Intent.RelativePath == route.RelativePath))
            {
                var creation = new MirrorPulseNamespaceCreationCoordinator(fileSystem, state, catalog, router, namespaceExecution, namespaceActor);
                if (await creation.TryDiscoverAsync(path, discoveredBinding, null, stats, cancellationToken, file.Kind == CloudItemKind.Directory, save).ConfigureAwait(false))
                    observation = (file, await file.InspectAsync(cancellationToken).ConfigureAwait(false));
            }
            var ordinaryBaseline = prior is not null && ordinaryCandidates.Contains(prior.ItemId) ? prior : null;
            if (_review is not null && !await _review.IsRegisteredForRescanAsync(router.GetRegistration(route.InstanceId, route.RootKey).RootId,
                path, observation.Item.Kind == CloudItemKind.Directory, ordinaryBaseline, observation.Snapshot.LocalBinding, cancellationToken).ConfigureAwait(false))
            {
                // Reuse the path review key so upgrading an old queue does not create a
                // second warning. This is not an upload command or a deletion receipt.
                var review = CreateBlock(route, path, MirrorPulseLocalOperationBlockReason.NamespaceIdentityReviewRequired);
                if (observation.Item is CloudFile && observation.Snapshot is
                    { Exists: true, IsPlaceholder: false, IsTombstone: false, LocalBinding: not null } &&
                    prior is { Kind: CloudItemKind.File, IsTombstone: false, RemoteRevision.Length: > 0 })
                    review = review with { Reason = MirrorPulseLocalOperationBlockReason.LocalReplacementConflict };
                await catalog.SaveBlockedLocalOperationAsync(review, cancellationToken).ConfigureAwait(false);
                if (observation.Item.Kind == CloudItemKind.Directory) blockedDirectories.Add(path + "/");
                continue;
            }
            if (observation.Item.Kind == CloudItemKind.Directory)
            {
                MirrorPulseMutationRecord? pendingDirectory = incomplete.SingleOrDefault(record => record.Intent.Origin == MirrorPulseMutationOrigin.Rescan &&
                    record.Intent.IsDirectory && record.Intent.InstanceId == route.InstanceId && record.Intent.RootKey == route.RootKey &&
                    record.Intent.RelativePath == route.RelativePath);
                // Discovery converts a local directory before the backend has seen it.
                // Publish that exact birth before probing any descendant on the Worker.
                var localBirth = await UnpublishedDirectoryAsync(observation.Snapshot, cancellationToken).ConfigureAwait(false);
                if (!observation.Snapshot.IsPlaceholder || pendingDirectory is not null || localBirth is not null)
                {
                    if (mutations is null)
                    {
                        await BlockAsync(route, path, MirrorPulseLocalOperationBlockReason.UnsupportedDirectoryCreate, cancellationToken).ConfigureAwait(false);
                        blockedDirectories.Add(path + "/");
                        continue;
                    }
                    var directoryIntent = pendingDirectory?.Intent ?? new MirrorPulseMutationIntent(StableId($"directory/{route.InstanceId}/{route.RootKey}/{route.RelativePath}/{observation.Snapshot.LocalBinding?.LocalFileId}/{observation.Snapshot.LocalFileId}/{observation.Snapshot.CreationTime:O}"),
                        route.InstanceId, route.RootKey, MirrorPulseWorkerChangeKind.Create, route.RelativePath, null, true,
                        null, null, null, MirrorPulseMutationOrigin.Rescan);
                    try
                    {
                        async ValueTask Confirm(string? revision, CancellationToken token)
                        {
                            MirrorPulseWorkerDirectoryEntry remote = await _readback.ReadMetadataAsync(directoryIntent, token).ConfigureAwait(false)
                                ?? throw new MirrorPulseMutationAmbiguousException("The accepted rescan directory has no metadata.");
                            var accepted = await catalog.ReadMutationAsync(directoryIntent.OperationId, token).ConfigureAwait(false)
                                ?? throw new MirrorPulseMutationAmbiguousException("Missing rescan directory acceptance.");
                            var confirmation = new MirrorPulseNamespaceDirectoryConfirmation(catalog, router, state, namespaceActor, namespaceExecution);
                            await confirmation.ConfirmAsync(fileSystem, accepted, remote, revision, localBirth, token).ConfigureAwait(false);
                        }
                        if (pendingDirectory is not null && pendingDirectory.State != MirrorPulseMutationState.Prepared)
                            await _executor.ReconcileAsync(pendingDirectory, _readback.VerifyAsync, Confirm, cancellationToken).ConfigureAwait(false);
                        else
                            await _executor.ExecuteAsync(directoryIntent, async token => await mutations.CreateDirectoryAsync(new(route.InstanceId,
                                route.RootKey, route.RelativePath, directoryIntent.OperationId), token).ConfigureAwait(false), Confirm, cancellationToken).ConfigureAwait(false);
                        count++;
                    }
                    catch (NotSupportedException)
                    {
                        await BlockAsync(route, path, MirrorPulseLocalOperationBlockReason.UnsupportedDirectoryCreate, cancellationToken).ConfigureAwait(false);
                        blockedDirectories.Add(path + "/");
                    }
                    catch (MirrorPulseWorkerMutationConflictException conflict)
                    {
                        await SaveConflictAsync(directoryIntent, path, conflict, cancellationToken).ConfigureAwait(false);
                        blockedDirectories.Add(path + "/");
                    }
                }
                continue;
            }
            MirrorPulseMutationRecord? pending = incomplete.SingleOrDefault(record => record.Intent.Origin == MirrorPulseMutationOrigin.Rescan &&
                record.Intent.InstanceId == route.InstanceId && record.Intent.RootKey == route.RootKey && record.Intent.RelativePath == route.RelativePath);
            if (pending is not null && pending.Intent.UploadBinding is null)
            {
                await catalog.SaveBlockedLocalOperationAsync(new(pending.Intent.OperationId, route.InstanceId, path,
                    MirrorPulseLocalOperationBlockReason.MissingUploadBinding, DateTimeOffset.UtcNow), cancellationToken).ConfigureAwait(false);
                throw new MirrorPulseMutationAmbiguousException("The historical rescan upload has no upload-time object binding.");
            }
            if (pending is null && observation.Snapshot.SynchronizationState == CloudSynchronizationState.InSync)
            {
                if (replacements.Count != 0 && prior is { RemoteRevision.Length: > 0 } &&
                    observation.Item is CloudFile restored && observation.Snapshot.ItemId == prior.ItemId)
                {
                    var review = CreateBlock(route, path, MirrorPulseLocalOperationBlockReason.NamespaceIdentityReviewRequired);
                    if (replacements.Contains(review.OperationId))
                    {
                        var root = router.GetRegistration(route.InstanceId, route.RootKey);
                        var remote = await stats.StatAsync(new(route.InstanceId, route.RelativePath, route.RootKey), cancellationToken).ConfigureAwait(false);
                        var fresh = await restored.InspectAsync(cancellationToken).ConfigureAwait(false);
                        if (remote == prior.RemoteRevision && fresh.ItemId == prior.ItemId && fresh.RemoteId == prior.RemoteId &&
                            fresh.LocalBinding == observation.Snapshot.LocalBinding &&
                            MirrorPulseJournalContentPolicy.IsAcceptedObservation(fresh, root, remote))
                            await catalog.CompleteVerifiedReplacementAsync(review with
                            {
                                Reason = MirrorPulseLocalOperationBlockReason.LocalReplacementConflict,
                                ObservedAt = scanStarted
                            }, cancellationToken).ConfigureAwait(false);
                    }
                }
                if (newFile is null && _review is not null && observation.Item is CloudFile pinned &&
                    prior is { RemoteRevision.Length: > 0 } && prior.ItemId == observation.Snapshot.ItemId &&
                    observation.Snapshot is { IsPlaceholder: true, PinState: CloudPinState.Pinned, ModifiedDataSize: 0 } &&
                    observation.Snapshot.ContentAvailability != CloudContentAvailability.FullyAvailable)
                    PinnedFileObserved?.Invoke(pinned.RelativePath);
                // A fully downloaded file may outlive the Host that served it.
                // Never infer residency from a path or a pin bit alone.
                if (newFile is null && _review is not null && observation.Item is CloudFile resident &&
                    prior is { RemoteRevision.Length: > 0 } && prior.ItemId == observation.Snapshot.ItemId &&
                    observation.Snapshot is
                    {
                        IsPlaceholder: true, PinState: CloudPinState.Unpinned,
                        ContentAvailability: CloudContentAvailability.FullyAvailable, ModifiedDataSize: 0
                    } &&
                    !observation.Snapshot.PlaceholderIdentity.IsEmpty)
                    ResidentFileObserved?.Invoke(resident, observation.Snapshot);
                continue;
            }
            if (observation.Snapshot.IsPlaceholder && observation.Snapshot.ContentAvailability != CloudContentAvailability.FullyAvailable)
            {
                await BlockAsync(route, path, MirrorPulseLocalOperationBlockReason.IncompleteLocalContent, cancellationToken).ConfigureAwait(false);
                continue;
            }
            await using var content = new FileStream(observation.Item.FullPath, FileMode.Open, FileAccess.Read,
                FileShare.Read, 64 * 1024, FileOptions.Asynchronous);
            // The upload read handle prevents writes and replacement while the public snapshot
            // captures the object and previous identity. Never substitute this observation for
            // a historical intent's binding.
            CloudItemSnapshot lockedSnapshot = await observation.Item.InspectAsync(cancellationToken).ConfigureAwait(false);
            MirrorPulseUploadBinding binding = await _contentConfirmation.CaptureUploadBindingAsync((CloudFile)observation.Item,
                lockedSnapshot, cancellationToken).ConfigureAwait(false);
            if (observation.Snapshot.LocalBinding != lockedSnapshot.LocalBinding ||
                pending is not null && pending.Intent.UploadBinding!.LocalObject != binding.LocalObject)
                throw new MirrorPulseMutationAmbiguousException("The upload object changed after discovery or historical acceptance.");
            if (_review is not null && !observation.Snapshot.IsPlaceholder &&
                (ordinaryBaseline is null || binding.NamespaceIdentity is not { } predecessor ||
                    predecessor.ItemId != ordinaryBaseline.ItemId || predecessor.RemoteId != ordinaryBaseline.RemoteId))
                throw new MirrorPulseMutationAmbiguousException("The ordinary file changed identity after inventory.");
            string hash = Convert.ToHexString(await SHA256.HashDataAsync(content, cancellationToken).ConfigureAwait(false));
            content.Position = 0;
            string? expected = string.IsNullOrEmpty(prior?.RemoteRevision) ? null : prior.RemoteRevision;
            if (save is not null)
            {
                if (expected is not null || binding.LocalObject != save.Replacement ||
                    !lockedSnapshot.IsPlaceholder || lockedSnapshot.ItemId != save.ReplacementItemId ||
                    lockedSnapshot.RemoteRevision is not null || path != newFile) return 0;
                expected = save.Revision;
            }
            bool ordinary = !lockedSnapshot.IsPlaceholder && ordinaryBaseline is not null &&
                binding.Preparation == MirrorPulseContentPreparation.ConvertRegularFile &&
                binding.NamespaceIdentity is not null;
            if (pending is null && expected is not null && prior is not null &&
                lockedSnapshot.ItemId == prior.ItemId && lockedSnapshot.RemoteId == prior.RemoteId &&
                lockedSnapshot.RemoteRevision == expected &&
                (ordinary || binding.Preparation == MirrorPulseContentPreparation.ReplacePlaceholderIdentity))
            {
                var proof = await catalog.ReadAcknowledgedContentProofAsync(route.InstanceId, route.RootKey, prior.ItemId, expected,
                    binding.LocalObject, cancellationToken).ConfigureAwait(false);
                if (proof is not null && proof.RemoteId == prior.RemoteId && proof.Length == content.Length &&
                    proof.AcceptedItemId == prior.ItemId && proof.AcceptedRevision == expected &&
                    string.Equals(proof.Sha256, hash, StringComparison.OrdinalIgnoreCase) &&
                    (ordinary ? binding.NamespaceIdentity!.AcceptanceOperationId == proof.OperationId :
                        lockedSnapshot.PlaceholderIdentity.Span.SequenceEqual(new CloudPlaceholderIdentity(prior.ItemId, proof.RemoteId, expected).Encode())))
                {
                    // A pending Move owns its original remote baseline.
                    if (pendingMoves.Contains(prior.ItemId)) continue;
                    if (directories is not null)
                    {
                        var remote = await FindRemoteAsync(route, cancellationToken).ConfigureAwait(false);
                        var root = router.GetRegistration(route.InstanceId, route.RootKey);
                        var acceptedIdentity = new CloudPlaceholderIdentity(proof.AcceptedItemId, proof.RemoteId, expected);
                        if (remote.RemoteRevision == expected && remote.Length == proof.Length &&
                            remote.ItemKind == "File" && MirrorPulsePlaceholderIdentity.IdentifiesBackendObject(root, remote.RemoteId, acceptedIdentity))
                        {
                            // Recheck the exact bytes and binding under native protection.
                            // Do not issue a second Worker write for an unchanged file.
                            await router.RequireCurrentCallbackAsync(route, acceptedIdentity.Encode(), cancellationToken).ConfigureAwait(false);
                            await content.DisposeAsync().ConfigureAwait(false);
                            var receipt = await _contentConfirmation.ReconfirmObservedContentAsync(
                                (CloudFile)observation.Item, proof, ordinary ? binding : null, cancellationToken).ConfigureAwait(false);
                            if (!receipt.MayAcknowledge)
                                throw new MirrorPulseMutationAmbiguousException(
                                    $"Accepted rescan content could not be reconfirmed ({receipt.Outcome}, {receipt.Stage}, {receipt.NativeStage}, ordinary={ordinary}, prepared={receipt.NativeIdentityPrepared}, applied={receipt.NativeApplied}, error={receipt.NativeErrorHResult:X8}).");
                            continue;
                        }
                    }
                }
            }
            var intent = pending?.Intent ?? new MirrorPulseMutationIntent(StableId($"upload/{route.InstanceId}/{route.RootKey}/{route.RelativePath}/{expected}/{hash}/{binding.LocalObject.VolumeSerialNumber:X16}/{binding.LocalObject.SyncRootFileId:N}/{binding.LocalObject.LocalFileId:N}"),
                route.InstanceId, route.RootKey, MirrorPulseWorkerChangeKind.ContentUpdate, route.RelativePath, null, false,
                expected, content.Length, hash, MirrorPulseMutationOrigin.Rescan, binding);
            if (intent.ContentLength != content.Length || intent.ContentSha256 != hash) throw new MirrorPulseMutationAmbiguousException();
            try
            {
                async ValueTask Acknowledge(string? revision, CancellationToken token)
                {
                    // Release the upload handle before CfSharp acquires its protected owner.
                    // Durable acceptance retains the original binding and bytes across this gap.
                    await content.DisposeAsync().ConfigureAwait(false);
                    MirrorPulseContentAcceptanceProof? proof = await catalog.ReadContentAcceptanceProofAsync(intent.OperationId, token).ConfigureAwait(false);
                    if (proof is null)
                    {
                        MirrorPulseWorkerDirectoryEntry remote = await FindRemoteAsync(route, token).ConfigureAwait(false);
                        if (remote.RemoteRevision != revision) throw new MirrorPulseMutationAmbiguousException();
                        CloudPlaceholderIdentity identity = await router.CreateCurrentFileIdentityAsync(route.InstanceId, route.RootKey, remote.RemoteId, revision, token).ConfigureAwait(false);
                        proof = new(intent.OperationId, intent.UploadBinding!, identity.ItemId, identity.RemoteId, revision,
                            intent.ContentLength!.Value, intent.ContentSha256!);
                        await catalog.SaveContentAcceptanceProofAsync(proof, token).ConfigureAwait(false);
                        AcceptanceCheckpoint?.Invoke(intent);
                    }
                    MirrorPulseContentConfirmationReceipt receipt = await _contentConfirmation.ConfirmAsync(
                        fileSystem.GetFile(path), proof, token).ConfigureAwait(false);
                    if (!receipt.MayAcknowledge)
                        throw new MirrorPulseMutationAmbiguousException($"Local content confirmation requires recovery ({receipt.Outcome}).");
                }
                if (pending is not null && pending.State != MirrorPulseMutationState.Prepared)
                    await _executor.ReconcileAsync(pending, _readback.VerifyAsync, Acknowledge, cancellationToken).ConfigureAwait(false);
                else
                {
                    string? actual = await stats.StatAsync(new(route.InstanceId, route.RelativePath, route.RootKey), cancellationToken).ConfigureAwait(false);
                    if (actual != expected) throw new MirrorPulseWorkerMutationConflictException(expected, actual);
                    await _executor.ExecuteAsync(intent, async token => await uploads.UploadAsync(new(route.InstanceId,
                        route.RelativePath, expected, content, content.Length, intent.OperationId, intent.ContentSha256, route.RootKey), token).ConfigureAwait(false), Acknowledge, cancellationToken).ConfigureAwait(false);
                }
                count++;
            }
            catch (MirrorPulseWorkerMutationConflictException conflict)
            {
                await SaveConflictAsync(intent, path, conflict, cancellationToken).ConfigureAwait(false);
            }
        }
        if (newFile is not null) return count;
        // A complete discovery can establish absence, never user consent to delete
        // remote data. Only reconcile earlier effects that have already started.
        foreach (CloudItemState item in known.Where(item => !observations.ContainsKey(NormalizePath(item.RelativePath)) && !string.IsNullOrEmpty(item.RemoteRevision)))
        {
            // An executing or accepted batch retains the original source effect
            // while the separate official journal acknowledgement is pending.
            if (atomicDeletes.Contains(item.ItemId)) continue;
            string path = NormalizePath(item.RelativePath);
            MirrorPulseRoutedItem route;
            try { route = router.ResolvePath(path); }
            catch (IOException) { continue; }
            if (route.RelativePath.Length == 0 || !enabled.Any(root => root.InstanceId == route.InstanceId && root.UniquenessKey == route.RootKey)) continue;
            if (item.IsTombstone && completedDeletions[item.ItemId].Any(completed =>
                completed.InstanceId == route.InstanceId && completed.RootKey == route.RootKey && completed.RelativePath == route.RelativePath &&
                completed.IsDirectory == (item.Kind == CloudItemKind.Directory) && completed.ExpectedRevision == item.RemoteRevision)) continue;
            string parent = path[..path.LastIndexOf('/')];
            if (blockedDirectories.Any(prefix => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) ||
                (!observations.ContainsKey(parent) && !enabled.Any(root => root.DirectoryName == parent))) continue;
            CloudItem reference = item.Kind == CloudItemKind.File ? fileSystem.GetFile(path) : fileSystem.GetDirectory(path);
            if ((await reference.InspectAsync(cancellationToken).ConfigureAwait(false)).Exists)
                throw new IOException("A missing-path candidate changed during discovery.");
            // The explicit inbound decision already settled this generation. It is
            // distinct from an unexplained local disappearance.
            if (item.IsTombstone && await catalog.HasCompletedRemoteDeleteAsync(
                router.GetRegistration(route.InstanceId, route.RootKey), item.ItemId, item.RemoteId, path,
                item.Kind == CloudItemKind.Directory, item.RemoteRevision, cancellationToken).ConfigureAwait(false)) continue;
            if (item.Kind == CloudItemKind.Directory)
            {
                await BlockAsync(route, path, MirrorPulseLocalOperationBlockReason.UnsupportedRescanDirectoryDeletion, cancellationToken).ConfigureAwait(false);
                continue;
            }
            var intent = new MirrorPulseMutationIntent(StableId($"delete/{route.InstanceId}/{route.RootKey}/{route.RelativePath}/{item.RemoteRevision}"),
                route.InstanceId, route.RootKey, MirrorPulseWorkerChangeKind.Delete, route.RelativePath, null, false,
                item.RemoteRevision, null, null, MirrorPulseMutationOrigin.Rescan);
            try
            {
                async ValueTask Acknowledge(string? _, CancellationToken token)
                {
                    await using ICloudStateTransaction transaction = await state.OpenStore.BeginTransactionAsync(token).ConfigureAwait(false);
                    await transaction.Items.UpsertAsync(new(item.ItemId, item.RemoteId, item.RelativePath, item.Kind,
                        item.RemoteRevision, item.LocalFileId, true, DateTimeOffset.UtcNow), token).ConfigureAwait(false);
                    await transaction.CommitAsync(token).ConfigureAwait(false);
                }
                MirrorPulseMutationRecord? record = await catalog.ReadMutationAsync(intent.OperationId, cancellationToken).ConfigureAwait(false);
                if (record is null || record.State == MirrorPulseMutationState.Prepared)
                {
                    var reviewId = MirrorPulseProductCatalog.MissingReviewId(route.InstanceId, item.ItemId, item.RemoteRevision);
                    await catalog.SaveBlockedLocalOperationAsync(new(reviewId, route.InstanceId, path,
                        MirrorPulseLocalOperationBlockReason.LocalDeletionReviewRequired, DateTimeOffset.UtcNow), cancellationToken)
                        .ConfigureAwait(false);
                    continue;
                }
                if (record.Intent != intent)
                    throw new MirrorPulseMutationAmbiguousException("The historical deletion targets a different observation.");
                await _executor.ReconcileAsync(record, _readback.VerifyAsync, Acknowledge, cancellationToken).ConfigureAwait(false);
                count++;
            }
            catch (MirrorPulseWorkerMutationConflictException conflict) { await SaveConflictAsync(intent, path, conflict, cancellationToken).ConfigureAwait(false); }
        }
        return count;
    }

    private async ValueTask<MirrorPulseWorkerDirectoryEntry> FindRemoteAsync(MirrorPulseRoutedItem route, CancellationToken token)
    {
        if (directories is null) throw new NotSupportedException("The Worker must provide remote metadata for reconciliation.");
        string relative = NormalizePath(route.RelativePath);
        int separator = relative.LastIndexOf('/');
        string parent = separator < 0 ? string.Empty : relative[..separator];
        ReadOnlyMemory<byte> cursor = ReadOnlyMemory<byte>.Empty;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int pageIndex = 0; pageIndex < 10000; pageIndex++)
        {
            MirrorPulseWorkerDirectoryPage page = await directories.ReadDirectoryPageAsync(new(route.InstanceId, parent, cursor, 256, route.RootKey), token).ConfigureAwait(false);
            MirrorPulseWorkerDirectoryEntry? entry = page.Entries.SingleOrDefault(candidate => NormalizePath(candidate.RelativePath) == relative && !candidate.IsDeleted);
            if (entry is not null) return entry;
            if (page.IsComplete) throw new FileNotFoundException("The confirmed remote item has no metadata.");
            cursor = page.ContinuationCursor;
            if (cursor.IsEmpty || !seen.Add(Convert.ToHexString(SHA256.HashData(cursor.Span)))) throw new InvalidDataException("The reconciliation cursor did not advance.");
        }
        throw new InvalidDataException("The reconciliation directory exceeded its page limit.");
    }

    private async ValueTask BlockAsync(MirrorPulseRoutedItem route, string path, MirrorPulseLocalOperationBlockReason reason, CancellationToken token) =>
        await catalog.SaveBlockedLocalOperationAsync(CreateBlock(route, path, reason), token).ConfigureAwait(false);

    internal static MirrorPulseBlockedLocalOperation CreateBlock(MirrorPulseRoutedItem route, string path, MirrorPulseLocalOperationBlockReason reason) =>
        new(StableId($"blocked/{route.InstanceId}/{path}/{reason}"), route.InstanceId, path, reason, DateTimeOffset.UtcNow);

    private async ValueTask SaveConflictAsync(MirrorPulseMutationIntent intent, string path, MirrorPulseWorkerMutationConflictException conflict, CancellationToken token)
    {
        var record = new MirrorPulseConflictRecord(intent.OperationId, intent.InstanceId, intent.OperationId.ToString("D"), path,
            MirrorPulseConflictReason.StaleRemoteRevision, MirrorPulseVersionComparison.Diverged, conflict.ExpectedRevision,
            conflict.ActualRevision, DateTimeOffset.UtcNow);
        await catalog.SaveUploadConflictAsync(record, token).ConfigureAwait(false);
        conflicts?.Upsert(record);
        if (notifications is not null)
        {
            try { await notifications.NotifyAsync(record, token).ConfigureAwait(false); }
            catch (Exception exception) when (exception is not OperationCanceledException) { }
        }
    }

    private async ValueTask<Guid?> UnpublishedDirectoryAsync(CloudItemSnapshot snapshot, CancellationToken token)
    {
        if (_review is null || !snapshot.IsPlaceholder || snapshot.RemoteRevision is not null ||
            snapshot.LocalBinding is not { } binding || snapshot.ItemId is not { } itemId) return null;
        var member = await catalog.ReadNamespaceMemberByBindingAsync(
            new(binding.VolumeSerialNumber, binding.SyncRootFileId, binding.LocalFileId), token).ConfigureAwait(false);
        if (member is not { IsDirectory: true, Origin: MirrorPulseNamespaceMemberOrigin.ProtectedBirth }) return null;
        var birth = await catalog.ReadNamespaceBirthAsync(member.OriginId, token).ConfigureAwait(false);
        if (birth?.Origin != MirrorPulseNamespaceBirthOrigin.LocalDiscovery) return null;
        var plan = await catalog.ReadNamespaceBirthPlanAsync(member.OriginId, token).ConfigureAwait(false);
        if (plan is null || plan.ItemId != itemId || plan.RemoteRevision is not null || plan.RemoteId != snapshot.RemoteId) return null;
        var identity = await catalog.ReadNamespaceMemberIdentityAsync(member.MemberId, token).ConfigureAwait(false);
        return identity.AcceptanceOperationId is null && identity.ItemId == itemId && identity.RemoteId == plan.RemoteId ? itemId : null;
    }

    // CfSharp's local objects and official store use Windows separators. Product
    // routing, subtree membership and mutation keys use one portable spelling.
    private static string NormalizePath(string path) => path.Replace('\\', '/');
    private static Guid StableId(string value) => new(SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0, 16));
}
