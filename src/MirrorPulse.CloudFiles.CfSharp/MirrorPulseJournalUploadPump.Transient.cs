using CfSharp;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp;

public sealed partial class MirrorPulseJournalUploadPump
{
    private readonly MirrorPulseFullRescanPolicy? _inventory;

    private static readonly System.Buffers.SearchValues<char> WordHexDigits = System.Buffers.SearchValues.Create("0123456789abcdefABCDEF");

    // Word creates a staging file before it replaces the document. Defer
    // conversion while it is active. A durable lookalike remains eligible.
    internal static bool IsActiveWordStage(string path)
    {
        var name = Path.GetFileName(path);
        if (name.Length != 12 || !name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
            !(name.StartsWith("~WRD", StringComparison.OrdinalIgnoreCase) ||
              name.StartsWith("~WRL", StringComparison.OrdinalIgnoreCase)) ||
            name.AsSpan(4, 4).ContainsAnyExcept(WordHexDigits)) return false;
        var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(path);
        return age >= TimeSpan.Zero && age < TimeSpan.FromSeconds(5);
    }

    internal static bool IsOfficeOwnerFile(string path)
    {
        var name = Path.GetFileName(path);
        return name.StartsWith("~$", StringComparison.Ordinal) &&
            Path.GetExtension(name).ToUpperInvariant() is ".DOC" or ".DOCX" or ".DOCM" or ".XLS" or ".XLSX" or ".XLSM" or
                ".PPT" or ".PPTX" or ".PPTM";
    }

    // A short-lived file may already be gone when the OS delivers Create. In
    // particular, a rename or atomic save may leave some observations unbound.
    // Never assign an ItemId by name. Only reconcile a closed set of *new*
    // names by independently proving the final inventory. No remote move/delete.
    private async ValueTask<bool?> TryReconcileTransientCreationAsync(MirrorPulseWorkerChangeCommand first, CancellationToken token)
    {
        if (_inventory is null || _discovery is null || (first.Kind != MirrorPulseWorkerChangeKind.Create &&
            first is not { Kind: MirrorPulseWorkerChangeKind.ContentUpdate, ItemId: null }) ||
            first.IsDirectory || _planningBatch?.CompleteWindow is not { Count: > 1 } window) return null;
        static string Key(string path) => path.Replace('\\', '/');
        string start = Key(first.RelativePath);
        var comparer = StringComparer.OrdinalIgnoreCase;
        bool SameRoute(MirrorPulseWorkerChangeCommand row) => row.InstanceId == first.InstanceId && row.RootKey == first.RootKey;
        if (!window.Any(row => SameRoute(row) && row.Kind is MirrorPulseWorkerChangeKind.Move or MirrorPulseWorkerChangeKind.Delete &&
            (comparer.Equals(Key(row.RelativePath), start) || row.PreviousRelativePath is { } from && comparer.Equals(Key(from), start))))
            return null;
        var names = new HashSet<string>(comparer) { start };
        var moves = window.Where(row => SameRoute(row) && row.Kind == MirrorPulseWorkerChangeKind.Move).ToArray();
        int previous;
        do
        {
            previous = names.Count;
            foreach (var move in moves)
            {
                if (move.PreviousRelativePath is not { } from) continue;
                if (names.Contains(Key(from)) || names.Contains(Key(move.RelativePath)))
                {
                    names.Add(Key(from));
                    names.Add(Key(move.RelativePath));
                }
            }
            if (names.Count > 256) return null;
        } while (previous != names.Count);
        var rows = window.Where(row => SameRoute(row) && (names.Contains(Key(row.RelativePath)) ||
            row.PreviousRelativePath is { } from && names.Contains(Key(from)))).OrderBy(row => row.Sequence).ToArray();
        if (rows[0].OperationId != first.OperationId || rows.Any(row => row.IsDirectory ||
            row.PreviousInstanceId is not null || row.PreviousRootKey is { } key && key != first.RootKey)) return null;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) &&
            await TryObservedSaveAsync(rows, token).ConfigureAwait(false) is { } settled) return settled;
        var ready = _planningBatch.ReadyCommands.Select(row => row.OperationId).ToHashSet();
        var final = new HashSet<string>(comparer);
        // An Office owner file may be opened and removed repeatedly without
        // another Create. It cannot grant deletion or upload authority.
        bool owner = names.Count == 1 && IsOfficeOwnerFile(start) &&
            rows.Any(row => row.Kind == MirrorPulseWorkerChangeKind.Delete) &&
            rows.All(row => row.Kind is MirrorPulseWorkerChangeKind.Create or MirrorPulseWorkerChangeKind.Delete or
                MirrorPulseWorkerChangeKind.ContentUpdate);

        if (!owner && first.ItemId is not null && rows.All(row => row.ItemId == first.ItemId)) return null;
        foreach (var row in rows)
        {
            if (!ready.Contains(row.OperationId)) return false;
            if (owner) continue;
            string path = Key(row.RelativePath);
            switch (row.Kind)
            {
                case MirrorPulseWorkerChangeKind.Create:
                    if (!final.Add(path)) return null;
                    break;
                case MirrorPulseWorkerChangeKind.ContentUpdate:
                    if (!final.Contains(path))
                    {
                        // An unbound write can be delivered just before Create or just
                        // after Delete. Never use it as a content or deletion authority.
                        // Data notifications can also precede the corresponding
                        // rename. Require the same window to establish this name
                        // independently before any observation can be settled.
                        if (row.ItemId is not null || !rows.Any(candidate =>
                            candidate.Kind is MirrorPulseWorkerChangeKind.Create or MirrorPulseWorkerChangeKind.Move &&
                            comparer.Equals(Key(candidate.RelativePath), path))) return null;
                    }
                    break;
                case MirrorPulseWorkerChangeKind.Move:
                    if (row.PreviousRelativePath is not { } from || !final.Remove(Key(from))) return null;
                    final.Add(path);
                    break;
                case MirrorPulseWorkerChangeKind.Delete:
                    if (!final.Remove(path)) return null;
                    break;
                default: return null;
            }
        }
        foreach (var row in rows)
        {
            if (await _catalog.ReadMutationAsync(row.OperationId, token).ConfigureAwait(false) is not null ||
                await _catalog.ReadJournalCoalescingOwnerAsync(row.OperationId, token).ConfigureAwait(false) is not null ||
                await _catalog.ReadSingleUploadRetryAsync(row.OperationId, token).ConfigureAwait(false) is not null) return null;
        }
        var root = _router.GetRegistration(first.InstanceId, first.RootKey);
        string Relative(string name) => root.DirectoryName + "/" + name;
        var confirmed = new Dictionary<string, Guid>(comparer);
        await using (var tx = await _state.OpenStore.BeginTransactionAsync(token).ConfigureAwait(false))
        {
            foreach (var row in rows)
            {
                var original = await tx.Operations.GetAsync(row.OperationId, token).ConfigureAwait(false);
                if (original is null || original.Sequence != row.Sequence || original.ItemId != row.ItemId) return false;
                if (owner && row.ItemId is { } ownerId &&
                    (await tx.Items.GetByItemIdAsync(ownerId, token).ConfigureAwait(false) is not { RemoteRevision: null } item ||
                     item.RemoteId != "local:" + ownerId.ToString("N") || Key(item.RelativePath) != Relative(start))) return false;
                if (row.ItemId is { } id && await tx.Items.GetByItemIdAsync(id, token).ConfigureAwait(false) is { } known &&
                    (known.RemoteRevision is not null || known.RemoteId != "local:" + id.ToString("N")))
                {
                    // A completed inventory may have published a subset before
                    // clearing the remaining journal associations. Verify each ID.
                    string? matched = final.FirstOrDefault(name => comparer.Equals(Relative(name), Key(known.RelativePath)));
                    if (known.IsTombstone || known.RemoteRevision is null || matched is null ||
                        confirmed.TryGetValue(matched, out var prior) && prior != id) return null;
                    confirmed[matched] = id;
                }
            }
            await tx.RollbackAsync(token).ConfigureAwait(false);
        }
        // Publish the original first when it still owns its native file reference.
        // Creating the successor first can otherwise change the projection at the old name.
        string? originalFirst = null;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) && final.Count == 2 &&
            OriginalBeforeReuse(rows) is { ItemId: { } movedId } moved)
        {
            var target = _fileSystem!.GetFile(Relative(Key(moved.RelativePath)));
            var snapshot = await target.InspectAsync(token).ConfigureAwait(false);
            if (snapshot is { Exists: true, IsPlaceholder: false, LocalBinding: { } binding })
            {
                await using var read = await _state.OpenStore.BeginTransactionAsync(token).ConfigureAwait(false);
                var local = await read.Items.GetByItemIdAsync(movedId, token).ConfigureAwait(false);
                if (local is not null && MirrorPulseNamespaceCreationCoordinator.MatchesLocalCreation(local,
                    target.RelativePath, MirrorPulseNamespaceBirthIdentityProjection.FileReference(binding.LocalFileId), movedId))
                    originalFirst = Key(moved.RelativePath);
                await read.RollbackAsync(token).ConfigureAwait(false);
            }
        }
        // Otherwise close later generations first. An earlier notification may reference the
        // successor's native file even when that successor was also renamed.
        var movedAt = rows.Where(row => row.Kind == MirrorPulseWorkerChangeKind.Move)
            .GroupBy(row => Key(row.RelativePath), comparer)
            .ToDictionary(group => group.Key, group => group.Last().Sequence, comparer);
        foreach (var name in names.OrderBy(final.Contains).ThenByDescending(name => comparer.Equals(name, originalFirst))
            .ThenByDescending(name => movedAt.GetValueOrDefault(name, long.MaxValue)))
        {
            var file = _fileSystem!.GetFile(Relative(name));
            var current = await file.InspectAsync(token).ConfigureAwait(false);
            string? remote = await _stats.StatAsync(new(first.InstanceId, name, first.RootKey), token).ConfigureAwait(false);
            if (!final.Contains(name))
            {
                if (current.Exists || remote is not null) return false;
                continue;
            }
            if (!current.Exists || confirmed.TryGetValue(name, out var required) &&
                (!current.IsPlaceholder || current.ItemId != required)) return false;
            if (!current.IsPlaceholder && remote is null)
            {
                var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(file.FullPath);
                if (age >= TimeSpan.Zero && age < TimeSpan.FromMilliseconds(500)) return false;
                var replacement = rows.LastOrDefault(row => row.Kind == MirrorPulseWorkerChangeKind.Move &&
                    comparer.Equals(Key(row.RelativePath), name));
                if (replacement?.PreviousRelativePath is { } old && !final.Contains(Key(old)) &&
                    rows.Any(row => row.Kind == MirrorPulseWorkerChangeKind.Create && comparer.Equals(Key(row.RelativePath), name)) &&
                    OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
                    await ProjectUnpublishedReplacementAsync(file, Relative(Key(old)), replacement, rows, token).ConfigureAwait(false);
                if (replacement?.PreviousRelativePath is { } reused && replacement.ItemId is not null &&
                    current.LocalBinding is { } observed && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
                {
                    var successors = rows.Where(row => row.Kind == MirrorPulseWorkerChangeKind.Move &&
                            row.Sequence > replacement.Sequence && row.PreviousRelativePath == reused)
                        .Select(row => Key(row.RelativePath)).Append(Key(reused))
                        .Where(candidate => final.Contains(candidate) && !comparer.Equals(candidate, name));
                    await SeparateReusedNameAsync(file, observed, successors.Select(candidate => _fileSystem.GetFile(Relative(candidate))),
                        replacement, rows, token).ConfigureAwait(false);
                }
                await _inventory.DiscoverNewFileAsync(root.RootId, Relative(name), token).ConfigureAwait(false);
                current = await file.InspectAsync(token).ConfigureAwait(false);
                remote = await _stats.StatAsync(new(first.InstanceId, name, first.RootKey), token).ConfigureAwait(false);
            }
            else if (current.IsPlaceholder && remote is not null &&
                !MirrorPulseJournalContentPolicy.IsAcceptedObservation(current, root, remote))
            {
                await _inventory.ResumeAcceptedFileAsync(root.RootId, file, remote, null, token).ConfigureAwait(false);
                current = await file.InspectAsync(token).ConfigureAwait(false);
                remote = await _stats.StatAsync(new(first.InstanceId, name, first.RootKey), token).ConfigureAwait(false);
            }
            if (!MirrorPulseJournalContentPolicy.IsAcceptedObservation(current, root, remote)) return false;
        }
        return await SettleObservedGroupAsync(rows, token, names.Where(name => !final.Contains(name))).ConfigureAwait(false);
    }

    // Scheduling only. The two files must each pass independent native discovery,
    // conditional upload and observation checks before the group can be acknowledged.
    internal static MirrorPulseWorkerChangeCommand? OriginalBeforeReuse(IReadOnlyList<MirrorPulseWorkerChangeCommand> rows)
    {
        if (rows.Count < 3 || rows[0] is not { Kind: MirrorPulseWorkerChangeKind.Create, ItemId: { } id } first ||
            id == Guid.Empty) return null;
        MirrorPulseWorkerChangeCommand? move = null;
        bool reused = false;
        long previous = 0;
        foreach (var row in rows)
        {
            if (row.Sequence <= previous || row.IsDirectory || row.InstanceId != first.InstanceId ||
                row.RootKey != first.RootKey || row.PreviousInstanceId is not null ||
                row.PreviousRootKey is { } key && key != first.RootKey) return null;
            previous = row.Sequence;
            if (ReferenceEquals(first, row)) continue;
            if (row.Kind == MirrorPulseWorkerChangeKind.Move && move is null && row.ItemId == id &&
                row.PreviousRelativePath == first.RelativePath &&
                !string.Equals(row.RelativePath, first.RelativePath, StringComparison.OrdinalIgnoreCase))
                move = row;
            else if (row.Kind == MirrorPulseWorkerChangeKind.Create && move is not null && !reused &&
                row.RelativePath == first.RelativePath && row.ItemId != id && row.PreviousRelativePath is null)
                reused = true;
            else if (row.Kind != MirrorPulseWorkerChangeKind.ContentUpdate || row.ItemId != id ||
                row.PreviousRelativePath is not null || row.RelativePath != (move ?? first).RelativePath)
                return null;
        }
        return reused ? move : null;
    }

    // Create can be delivered after the name has already been reused. In that case its
    // local-only row follows the rename carrying the file reference of the successor.
    // Never transfer that identity to the other object or use it for a remote effect.
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.26100")]
    private async ValueTask SeparateReusedNameAsync(CloudFile target, CloudLocalFileBinding observed,
        IEnumerable<CloudFile> successors,
        MirrorPulseWorkerChangeCommand move, MirrorPulseWorkerChangeCommand[] rows, CancellationToken token)
    {
        if (move.ItemId is not { } id || rows.Any(row => row.Kind == MirrorPulseWorkerChangeKind.Move &&
                row.PreviousRelativePath != move.PreviousRelativePath) ||
            rows.Any(row => row.Kind == MirrorPulseWorkerChangeKind.Delete) ||
            !rows.Any(row => row.Kind == MirrorPulseWorkerChangeKind.Create && row.Sequence < move.Sequence &&
                row.ItemId == id && row.RelativePath == move.PreviousRelativePath) ||
            !rows.Any(row => row.Kind == MirrorPulseWorkerChangeKind.Create && row.Sequence > move.Sequence &&
                row.RelativePath == move.PreviousRelativePath && row.ItemId != id)) return;

        long expected;
        await using (var read = await _state.OpenStore.BeginTransactionAsync(token).ConfigureAwait(false))
        {
            var candidate = await read.Items.GetByRelativePathAsync(target.RelativePath, token).ConfigureAwait(false);
            if (candidate?.LocalFileId is not { } reference ||
                reference == MirrorPulseNamespaceBirthIdentityProjection.FileReference(observed.LocalFileId) ||
                !MirrorPulseNamespaceCreationCoordinator.MatchesLocalCreation(candidate, target.RelativePath, reference, id)) return;
            expected = reference;
            await read.RollbackAsync(token).ConfigureAwait(false);
        }
        CloudFile? successor = null;
        foreach (var possible in successors)
        {
            if ((await possible.InspectAsync(token).ConfigureAwait(false)).LocalBinding is { } binding &&
                MirrorPulseNamespaceBirthIdentityProjection.FileReference(binding.LocalFileId) == expected)
            {
                successor = possible;
                break;
            }
        }
        if (successor is null) return;
        await using var oldName = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(successor, _router, token).ConfigureAwait(false);
        var other = await oldName.InspectAsync(token).ConfigureAwait(false);
        var accepted = await successor.InspectAsync(token).ConfigureAwait(false);
        if (other.IsDirectory || other.LinkCount != 1 || accepted is not { IsPlaceholder: true, ItemId: { } otherId } ||
            otherId == id || accepted.LocalBinding is not { } registered ||
            new MirrorPulseLocalFileBinding(registered.VolumeSerialNumber, registered.SyncRootFileId, registered.LocalFileId) != other.LocalObject ||
            await _catalog.ReadNamespaceMemberByBindingAsync(other.LocalObject, token).ConfigureAwait(false) is null) return;

        await using var lease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(target, _router, token).ConfigureAwait(false);
        var facts = await lease.InspectAsync(token).ConfigureAwait(false);
        if (facts.RootId != other.RootId || facts.IsDirectory || facts.LinkCount != 1 ||
            new MirrorPulseLocalFileBinding(observed.VolumeSerialNumber, observed.SyncRootFileId, observed.LocalFileId) != facts.LocalObject ||
            facts.LocalObject == other.LocalObject || facts.LocalObject.VolumeSerialNumber != other.LocalObject.VolumeSerialNumber ||
            await _catalog.ReadNamespaceMemberByBindingAsync(facts.LocalObject, token).ConfigureAwait(false) is not null) return;
        long index = lease.ReadOrdinaryFileIndex();
        long otherIndex = MirrorPulseNamespaceBirthIdentityProjection.FileReference(other.LocalObject.LocalFileId);
        if (index == 0 || otherIndex == 0 || otherIndex != expected || index == otherIndex ||
            index != MirrorPulseNamespaceBirthIdentityProjection.FileReference(facts.LocalObject.LocalFileId)) return;

        await using var tx = await _state.OpenStore.BeginTransactionAsync(token).ConfigureAwait(false);
        var prior = await tx.Items.GetByRelativePathAsync(target.RelativePath, token).ConfigureAwait(false);
        var current = await tx.Items.GetByRelativePathAsync(successor.RelativePath, token).ConfigureAwait(false);
        if (prior is null || !MirrorPulseNamespaceCreationCoordinator.MatchesLocalCreation(prior, target.RelativePath, otherIndex, id) ||
            current is not { IsTombstone: false, RemoteRevision.Length: > 0 } || current.ItemId != otherId) return;
        foreach (var row in rows)
        {
            var operation = await tx.Operations.GetAsync(row.OperationId, token).ConfigureAwait(false);
            if (operation is null || operation.Sequence != row.Sequence || operation.ItemId != row.ItemId ||
                operation.Kind.ToString() != row.Kind.ToString()) return;
        }
        await tx.Items.UpsertAsync(new CloudItemState(id, prior.RemoteId, prior.RelativePath, prior.Kind, null,
            otherIndex, true, prior.UpdatedAt), token).ConfigureAwait(false);
        Guid fresh = Guid.NewGuid();
        await tx.Items.UpsertAsync(new CloudItemState(fresh, "local:" + fresh.ToString("N"), target.RelativePath,
            CloudItemKind.File, null, index, false, DateTimeOffset.UtcNow), token).ConfigureAwait(false);
        await tx.CommitAsync(token).ConfigureAwait(false);
    }

    // Reconciliation can leave several unbound notifications for the same
    // already-accepted bytes. Settle only this closed prefix, with no revision
    // assignment to an unbound operation and no second Worker mutation.
    private async ValueTask<bool> TrySettleUnboundWritesAsync(MirrorPulseWorkerChangeCommand first,
        CloudItemSnapshot observed, string revision, string path, CancellationToken token)
    {
        if (_planningBatch?.CompleteWindow is not { Count: > 1 } window || _fileSystem is null ||
            observed.ItemId is null || observed.LocalBinding is null || _review is null) return false;
        var rows = window.Where(r => r.InstanceId == first.InstanceId && r.RootKey == first.RootKey &&
            (string.Equals(r.RelativePath, first.RelativePath, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(r.PreviousRelativePath, first.RelativePath, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (rows.Length is < 2 or > 32 || rows[0].OperationId != first.OperationId ||
            rows.Any(r => r.ItemId is not null || r.IsDirectory || r.RelativePath != first.RelativePath ||
                r.PreviousInstanceId is not null || r.PreviousRelativePath is not null ||
                r.Kind != MirrorPulseWorkerChangeKind.ContentUpdate && r != first)) return false;
        var ready = _planningBatch.ReadyCommands.Select(r => r.OperationId).ToHashSet();
        foreach (var row in rows)
            if (!ready.Contains(row.OperationId) ||
                await _catalog.ReadMutationAsync(row.OperationId, token).ConfigureAwait(false) is not null ||
                await _catalog.ReadJournalCoalescingOwnerAsync(row.OperationId, token).ConfigureAwait(false) is not null ||
                await _catalog.ReadSingleUploadRetryAsync(row.OperationId, token).ConfigureAwait(false) is not null) return false;
        await using (var tx = await _state.OpenStore.BeginTransactionAsync(token).ConfigureAwait(false))
        {
            foreach (var row in rows)
            {
                var original = await tx.Operations.GetAsync(row.OperationId, token).ConfigureAwait(false);
                if (original is null || original.ItemId is not null || original.Sequence != row.Sequence ||
                    original.AttemptCount != 0 || original.Kind.ToString() != row.Kind.ToString()) return false;
            }
            await tx.RollbackAsync(token).ConfigureAwait(false);
        }
        var current = await _fileSystem.GetFile(path).InspectAsync(token).ConfigureAwait(false);
        if (current.LocalBinding != observed.LocalBinding || current.ItemId != observed.ItemId ||
            !MirrorPulseJournalContentPolicy.IsAcceptedObservation(current,
                _router.GetRegistration(first.InstanceId, first.RootKey), revision)) return false;
        return await SettleObservedGroupAsync(rows, token).ConfigureAwait(false);
    }

    private async ValueTask<bool> SettleObservedGroupAsync(MirrorPulseWorkerChangeCommand[] rows, CancellationToken token,
        IEnumerable<string>? verifiedAbsent = null)
    {
        // Only the caller that checked both endpoints can nominate a vanished
        // path. Never infer absence from an Office suffix or from Delete alone.
        var reviews = new List<MirrorPulseBlockedLocalOperation>();
        if (verifiedAbsent is not null)
        {
            var first = rows[0];
            var root = _router.GetRegistration(first.InstanceId, first.RootKey);
            foreach (string name in verifiedAbsent)
            {
                string path = root.DirectoryName + "/" + name;
                var route = _router.ResolvePath(path);
                if (route.InstanceId != first.InstanceId || route.RootKey != first.RootKey) continue;
                var review = MirrorPulseFullRescanPolicy.CreateBlock(route, path,
                    MirrorPulseLocalOperationBlockReason.NamespaceIdentityReviewRequired);
                var file = _fileSystem!.GetFile(path);
                if ((await file.InspectAsync(token).ConfigureAwait(false)).Exists || file.Parent is not { } parent ||
                    (await parent.InspectAsync(token).ConfigureAwait(false)).LocalBinding is not { } binding) continue;
                var directory = await _catalog.ReadNamespaceMemberByBindingAsync(
                    new(binding.VolumeSerialNumber, binding.SyncRootFileId, binding.LocalFileId), token).ConfigureAwait(false);
                if (directory is not { IsDirectory: true } || directory.RootId != root.RootId ||
                    await _catalog.ReadNamespaceMemberChildAsync(directory.MemberId, Path.GetFileName(name), token).ConfigureAwait(false) is not null)
                    continue;
                reviews.Add(review);
            }
        }
        // No revision is assigned to any earlier generation, even on name reuse.
        await _feed.AcknowledgeAsync(rows.Select(row => new CloudLocalChangeAcknowledgement(row.OperationId, null)), token).ConfigureAwait(false);
        foreach (var row in rows)
        {
            _completedCoalescedOriginals.Add(row.OperationId);
            _runner.ClearRecoveredFault(row.OperationId);
            await _catalog.ClearBlockedLocalOperationAsync(row.OperationId, token).ConfigureAwait(false);
        }
        foreach (var review in reviews)
            await _catalog.CompletePathReviewAsync(review, token).ConfigureAwait(false);
        return true;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.26100")]
    private async ValueTask ProjectUnpublishedReplacementAsync(CloudFile file, string old,
        MirrorPulseWorkerChangeCommand move, MirrorPulseWorkerChangeCommand[] rows, CancellationToken token)
    {
        // Native replacement leaves two local projections if the watcher could
        // not bind Move. Retain the displaced generation as a tombstone. This
        // transition is forbidden for any previously accepted remote revision.
        await using var lease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(file, _router, token).ConfigureAwait(false);
        var facts = await lease.InspectAsync(token).ConfigureAwait(false);
        if (facts.IsDirectory || facts.LinkCount != 1 ||
            await _catalog.ReadNamespaceMemberByBindingAsync(facts.LocalObject, token).ConfigureAwait(false) is not null) return;
        long index = lease.ReadOrdinaryFileIndex();
        if (index == 0 || index != MirrorPulseNamespaceBirthIdentityProjection.FileReference(facts.LocalObject.LocalFileId)) return;
        await using var tx = await _state.OpenStore.BeginTransactionAsync(token).ConfigureAwait(false);
        var origin = await tx.Items.GetByRelativePathAsync(old.Replace('/', Path.DirectorySeparatorChar), token).ConfigureAwait(false);
        var target = await tx.Items.GetByRelativePathAsync(file.RelativePath, token).ConfigureAwait(false);
        bool CreatedHere(CloudItemState? item) => item is { IsTombstone: false, RemoteRevision: null, Kind: CloudItemKind.File } &&
            item.RemoteId == "local:" + item.ItemId.ToString("N") &&
            rows.Any(row => row.Kind == MirrorPulseWorkerChangeKind.Create && row.ItemId == item.ItemId && row.Sequence < move.Sequence);
        if (origin is null || target is null || !CreatedHere(origin) || !CreatedHere(target) || origin.LocalFileId is { } observedIndex && observedIndex != index ||
            target.LocalFileId is null || target.LocalFileId == index || move.ItemId is { } id && id != origin.ItemId ||
            await tx.Operations.GetAsync(move.OperationId, token).ConfigureAwait(false) is not { Kind: CloudStateOperationKind.Move } observed ||
            observed.Sequence != move.Sequence || observed.ItemId != move.ItemId) return;
        await tx.Items.UpsertAsync(new CloudItemState(target.ItemId, target.RemoteId, target.RelativePath,
            target.Kind, null, target.LocalFileId, true, target.UpdatedAt), token).ConfigureAwait(false);
        if (origin.LocalFileId is null)
        {
            // An unbound transient file cannot supply the successor's identity.
            // Retire both never-published rows and let discovery independently
            // register the retained ordinary object as a fresh local birth.
            Guid fresh = Guid.NewGuid();
            await tx.Items.UpsertAsync(new CloudItemState(fresh, "local:" + fresh.ToString("N"), file.RelativePath,
                CloudItemKind.File, null, index, false, DateTimeOffset.UtcNow), token).ConfigureAwait(false);
            await tx.Items.UpsertAsync(new CloudItemState(origin.ItemId, origin.RemoteId, origin.RelativePath,
                origin.Kind, null, null, true, origin.UpdatedAt), token).ConfigureAwait(false);
        }
        else await tx.Items.UpsertAsync(new CloudItemState(origin.ItemId, origin.RemoteId, file.RelativePath,
            origin.Kind, null, index, false, origin.UpdatedAt), token).ConfigureAwait(false);
        await tx.CommitAsync(token).ConfigureAwait(false);
    }
}
