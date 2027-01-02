using CfSharp;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp;

public sealed partial class MirrorPulseJournalUploadPump
{
    internal Action<MirrorPulseMutationIntent>? AcceptanceCheckpoint
    {
        init => _inventory!.AcceptanceCheckpoint = value;
    }

    // Match the lifecycle of each staging and backup name, not its spelling.
    // Reuse is valid only after the previous generation has relinquished that name.
    internal static bool TryPlanReplacement(MirrorPulseWorkerChangeCommand[] rows, MirrorPulseWorkerChangeCommand[] moves,
        out string name, out HashSet<string> temporary, bool allowRetiredStage = false)
    {
        static string Key(string path) => path.Replace('\\', '/');
        name = string.Empty;
        temporary = new(StringComparer.OrdinalIgnoreCase);
        if (rows.Length == 0 || moves.Length == 0) return false;
        // An overwrite rename has no outbound move. Every incoming file must
        // still close a matching create, even when a staging name is reused.
        string destination = Key(moves[^1].RelativePath);
        bool direct = moves.All(move => Key(move.RelativePath) == destination);
        int firstPair = direct ? moves.Length : moves.Length % 2;
        if (!direct && moves[firstPair].PreviousRelativePath is null) return false;
        name = direct ? destination : Key(moves[firstPair].PreviousRelativePath!);
        string? parent = Path.GetDirectoryName(name);
        var active = new Dictionary<string, (Guid? Id, bool Backup)>(StringComparer.OrdinalIgnoreCase);
        var generations = new Dictionary<string, HashSet<Guid>>(StringComparer.OrdinalIgnoreCase);
        var reservations = new Dictionary<string, Guid>(StringComparer.Ordinal);
        Guid? reservedMove = null;
        Guid? installed = null;
        var operations = new HashSet<Guid>();
        var earlyWrites = new HashSet<string>(StringComparer.Ordinal);
        int index = 0;
        long sequence = 0;
        foreach (var row in rows)
        {
            if (row.Sequence <= sequence || row.IsDirectory || row.InstanceId != rows[0].InstanceId ||
                row.RootKey != rows[0].RootKey || row.PreviousInstanceId is not null ||
                row.PreviousRootKey is { } key && key != row.RootKey || !operations.Add(row.OperationId)) return false;
            if (reservedMove is { } next && next != row.OperationId) return false;
            reservedMove = null;
            sequence = row.Sequence;
            string path = Key(row.RelativePath);
            if (Path.GetDirectoryName(path) != parent) return false;
            switch (row.Kind)
            {
                case MirrorPulseWorkerChangeKind.Create:
                    if (direct && row.ItemId is null) return false;
                    if (path == name || !Start(path, row.ItemId, false)) return false;
                    earlyWrites.Remove(path);
                    temporary.Add(path);
                    break;
                case MirrorPulseWorkerChangeKind.Move:
                    if (index >= moves.Length || moves[index] != row || row.PreviousRelativePath is not { } from) return false;
                    if (index < firstPair || (index - firstPair) % 2 == 1)
                    {
                        if (path != name || Path.GetDirectoryName(Key(from)) != parent) return false;
                        if (!active.ContainsKey(Key(from)) && allowRetiredStage && index == moves.Length - 1 &&
                            moves.Length <= 2 && row.ItemId is null && !temporary.Contains(Key(from)) &&
                            earlyWrites.Remove(Key(from)))
                        {
                            // Shape only. Projection must find a settled local tombstone
                            // for this exact source before recording a retirement.
                            temporary.Add(Key(from));
                        }
                        else if (!Finish(Key(from), row.ItemId, false)) return false;
                        installed = row.ItemId;
                    }
                    else
                    {
                        if (Key(from) != name || path == name ||
                            installed is not null && row.ItemId is not null && installed != row.ItemId ||
                            !Start(path, row.ItemId, true)) return false;
                        temporary.Add(path);
                    }
                    index++;
                    break;
                case MirrorPulseWorkerChangeKind.Delete:
                    if (active.TryGetValue(path, out var pending) && pending.Backup)
                    {
                        if (!Finish(path, row.ItemId, true)) return false;
                        break;
                    }
                    // ReplaceFile may reserve an empty backup name and release
                    // it just before moving the original there. Reuse can emit
                    // a second release with the same local journal identity.
                    if (!direct && index >= firstPair && index < moves.Length &&
                        (index - firstPair) % 2 == 0 && moves[index].ItemId is null &&
                        Key(moves[index].RelativePath) == path && row.ItemId is { } reservation &&
                        reservation != Guid.Empty)
                    {
                        reservedMove = moves[index].OperationId;
                        if (active.TryGetValue(path, out var slot))
                        {
                            if (slot.Id != reservation) return false;
                            active.Remove(path);
                            reservations[path] = reservation;
                        }
                        else if (!reservations.TryGetValue(path, out var previous) || previous != reservation ||
                            !generations.TryGetValue(path, out var released) || !released.Contains(reservation)) return false;
                        break;
                    }
                    return false;
                case MirrorPulseWorkerChangeKind.ContentUpdate:
                    // Unbound writes can arrive after a rename. Their item and bytes
                    // still have to pass the durable checks before settlement.
                    if (path != name && !active.ContainsKey(path) && !temporary.Contains(path))
                    {
                        // A write notification can precede the staging Create. Require
                        // that exact name to complete the same verified lifecycle.
                        if (row.ItemId is not null) return false;
                        earlyWrites.Add(path);
                    }
                    break;
                default:
                    return false;
            }
        }
        return earlyWrites.Count == 0 && index == moves.Length && active.Count == 0 && !temporary.Contains(name);

        bool Start(string path, Guid? id, bool backup) => active.TryAdd(path, (id, backup));

        bool Finish(string path, Guid? id, bool backup)
        {
            if (!active.Remove(path, out var current) || current.Backup != backup ||
                current.Id is not null && id is not null && id != current.Id) return false;
            // When the move is unbound, the feed can associate multiple creates
            // or deletes with the same path record. Only a bound move identifies
            // the transferred object. Projection still verifies the original,
            // the final native file, and every displaced local record.
            if (!generations.TryGetValue(path, out var seen)) generations.Add(path, seen = []);
            if ((current.Id ?? id) is not { } association) return seen.Add(Guid.Empty) && seen.Count == 1;
            if (association == Guid.Empty || seen.Contains(Guid.Empty)) return false;
            if (!seen.Add(association) && (backup ? current.Id : id) is not null) return false;
            return true;
        }
    }

    // An editor can rename the old file away, install a new file, then
    // remove the backup. Only a closed same-parent chain can replace a
    // previously accepted version. None of these observations authorize
    // a remote move or delete.
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.26100")]
    private async ValueTask<bool?> TryObservedSaveAsync(MirrorPulseWorkerChangeCommand[] rows, CancellationToken token)
    {
        var moves = rows.Where(r => r.Kind == MirrorPulseWorkerChangeKind.Move).ToArray();
        if (moves.Length == 0) return null;
        // Reopening and saving can append another replacement to this chain.
        // Wait for a quiet interval before taking a durable retirement receipt.
        var age = DateTimeOffset.UtcNow - rows[^1].ObservedAt;
        if (age >= TimeSpan.Zero && age < TimeSpan.FromSeconds(2)) return false;
        if (!TryPlanReplacement(rows, moves, out string name, out var temporary, allowRetiredStage: true)) return null;
        bool direct = moves.All(move => move.RelativePath.Replace('\\', '/') == name);
        if (!direct && moves.Length % 2 == 1) moves = moves[1..];
        var first = rows[0];
        var root = _router.GetRegistration(first.InstanceId, first.RootKey);
        string relative = root.DirectoryName + "/" + name;
        var ready = _planningBatch!.ReadyCommands.Select(r => r.OperationId).ToHashSet();
        foreach (var row in rows)
        {
            if (!ready.Contains(row.OperationId) ||
                await _catalog.ReadMutationAsync(row.OperationId, token).ConfigureAwait(false) is not null ||
                await _catalog.ReadJournalCoalescingOwnerAsync(row.OperationId, token).ConfigureAwait(false) is not null ||
                await _catalog.ReadSingleUploadRetryAsync(row.OperationId, token).ConfigureAwait(false) is not null) return false;
        }
        var file = _fileSystem!.GetFile(relative);
        var snapshot = await file.InspectAsync(token).ConfigureAwait(false);
        if (!snapshot.Exists || snapshot.LocalBinding is not { } b || file.Parent is not { } parent) return false;
        var binding = new MirrorPulseLocalFileBinding(b.VolumeSerialNumber, b.SyncRootFileId, b.LocalFileId);
        var last = moves[^1];
        var retained = await _catalog.ReadNamespaceRetirementAsync(last.OperationId, token).ConfigureAwait(false);
        MirrorPulseObservedSave? save = retained?.ObservedSave;
        if (retained is not null && (save is null || save.Replacement != binding || save.FirstMoveId != moves[0].OperationId ||
            retained.Intent.RelativePath != relative || retained.Intent.RootId != root.RootId)) return false;
        foreach (var path in temporary)
        {
            if ((await _fileSystem.GetFile(root.DirectoryName + "/" + path).InspectAsync(token).ConfigureAwait(false)).Exists ||
                await _stats.StatAsync(new(first.InstanceId, path, first.RootKey), token).ConfigureAwait(false) is not null) return false;
        }
        string? revision = await _stats.StatAsync(new(first.InstanceId, name, first.RootKey), token).ConfigureAwait(false);
        if (save is null)
        {
            if (revision is null || snapshot.IsPlaceholder || (await parent.InspectAsync(token).ConfigureAwait(false)).LocalBinding is not { } p)
                return null;
            var directory = await _catalog.ReadNamespaceMemberByBindingAsync(new(p.VolumeSerialNumber, p.SyncRootFileId, p.LocalFileId), token).ConfigureAwait(false);
            if (directory is null || directory.RootId != root.RootId) return false;
            var old = await _catalog.ReadNamespaceMemberChildAsync(directory.MemberId, Path.GetFileName(name), token).ConfigureAwait(false);
            if (old is null || old.IsDirectory || old.RootId != root.RootId ||
                await _catalog.ReadNamespaceMemberByBindingAsync(binding, token).ConfigureAwait(false) is not null) return false;
            var identity = await _catalog.ReadNamespaceMemberIdentityAsync(old.MemberId, token).ConfigureAwait(false);
            if (identity.ItemId is not { } id || identity.AcceptanceOperationId is not { } acceptance ||
                !direct && moves[0].ItemId is { } moved && moved != id) return false;
            var proof = await _catalog.ReadContentAcceptanceProofAsync(acceptance, token).ConfigureAwait(false);
            if (proof is null || proof.AcceptedItemId != id || proof.AcceptedRevision != revision ||
                proof.RemoteId != identity.RemoteId || proof.UploadBinding.LocalObject != old.LocalObject) return false;
            var protection = await MirrorPulseNamespaceProtectionProofReader.ReadMemberAsync(_catalog, old, token).ConfigureAwait(false);
            var intent = new MirrorPulseNamespaceRetirementIntent(1, last.OperationId, old.MemberId, root.RootId,
                old.LocalObject, relative, false, old.OwnerSid, protection.RoleSid, DateTimeOffset.UtcNow);
            save = new(acceptance, id, revision, binding, Guid.NewGuid(), moves[0].OperationId);
            if (!await ProjectObservedSaveAsync(file, rows, save, intent, token).ConfigureAwait(false)) return false;
        }
        else if (!snapshot.IsPlaceholder && !await ProjectObservedSaveAsync(file, rows, save, retained!.Intent, token, true).ConfigureAwait(false))
            return false;

        if (revision is not null && !MirrorPulseJournalContentPolicy.IsAcceptedObservation(snapshot, root, revision))
        {
            if (revision == save.Revision)
                await _inventory!.PublishObservedSaveAsync(root.RootId, relative, save, token).ConfigureAwait(false);
            if (snapshot.IsPlaceholder)
                await _inventory!.ResumeAcceptedFileAsync(root.RootId, file, revision, save.Revision, token).ConfigureAwait(false);
            snapshot = await file.InspectAsync(token).ConfigureAwait(false);
            revision = await _stats.StatAsync(new(first.InstanceId, name, first.RootKey), token).ConfigureAwait(false);
        }
        if (snapshot.LocalBinding != b || !MirrorPulseJournalContentPolicy.IsAcceptedObservation(snapshot, root, revision)) return false;
        var current = await _catalog.ReadNamespaceMemberByBindingAsync(binding, token).ConfigureAwait(false);
        if (current is null || (await _catalog.ReadNamespaceMemberIdentityAsync(current.MemberId, token).ConfigureAwait(false)).AcceptanceOperationId is not { } accepted ||
            (await _catalog.ReadContentAcceptanceProofAsync(accepted, token).ConfigureAwait(false))?.AcceptedRevision != revision) return false;
        await _catalog.CompleteObservedSaveReviewAsync(last.OperationId, current.MemberId,
            first.InstanceId, accepted, token).ConfigureAwait(false);
        return await SettleObservedGroupAsync(rows, token, temporary).ConfigureAwait(false);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.26100")]
    private async Task<bool> ProjectObservedSaveAsync(CloudFile file, MirrorPulseWorkerChangeCommand[] rows,
        MirrorPulseObservedSave save, MirrorPulseNamespaceRetirementIntent intent, CancellationToken token, bool replay = false)
    {
        await using var lease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(file, _router, token).ConfigureAwait(false);
        var facts = await lease.InspectAsync(token).ConfigureAwait(false);
        if (facts.LocalObject != save.Replacement || facts.IsDirectory || facts.LinkCount != 1 ||
            facts.OwnerSid != intent.OwnerSid || facts.RelativePath != intent.RelativePath || facts.RootId != intent.RootId) return false;
        // Validate inherited permissions before releasing the old name or
        // changing any projection. Discovery repeats this check under its actor.
        if (file.Parent is not { } parent) return false;
        await using var parentLease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(parent, _router, token).ConfigureAwait(false);
        var parentFacts = await parentLease.InspectAsync(token).ConfigureAwait(false);
        if (parentFacts.RootId != intent.RootId || !parentFacts.IsDirectory || parentFacts.OwnerSid != intent.OwnerSid ||
            !MirrorPulseWindowsNamespaceInheritance.MatchesDiscoveredFile(
                MirrorPulseWindowsNamespaceInheritance.CreateInheritedDacl(parentFacts.Dacl, false), facts.Dacl)) return false;
        long index = lease.ReadOrdinaryFileIndex();
        if (index == 0 || index != MirrorPulseNamespaceBirthIdentityProjection.FileReference(save.Replacement.LocalFileId)) return false;
        using var read = File.OpenHandle(file.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        await using var tx = await _state.OpenStore.BeginTransactionAsync(token).ConfigureAwait(false);
        var target = await tx.Items.GetByRelativePathAsync(file.RelativePath, token).ConfigureAwait(false);
        if (target?.ItemId == save.ReplacementItemId && replay)
            return MirrorPulseNamespaceCreationCoordinator.MatchesLocalCreation(target, file.RelativePath, index, save.ReplacementItemId);
        var created = rows.Where(r => r.Kind == MirrorPulseWorkerChangeKind.Create).Select(r => r.ItemId).ToHashSet();
        var incoming = rows.Single(r => r.OperationId == intent.OperationId);
        var displaced = new Dictionary<Guid, CloudItemState>();
        foreach (var row in rows)
        {
            var operation = await tx.Operations.GetAsync(row.OperationId, token).ConfigureAwait(false);
            if (operation is null || operation.Sequence != row.Sequence || operation.ItemId != row.ItemId) return false;
            if (row.ItemId is not { } item || item == save.OriginalItemId) continue;
            if (await tx.Items.GetByItemIdAsync(item, token).ConfigureAwait(false) is not { } candidate ||
                candidate.RemoteRevision is not null || candidate.RemoteId != "local:" + item.ToString("N") ||
                candidate.Kind != CloudItemKind.File) return false;
            if (!created.Contains(item))
            {
                // A later backup in a repeated save can acquire an identity only
                // on deletion. Never use this observation as a replacement source.
                string path = row.RelativePath.Replace('\\', '/');
                if (row.Kind != MirrorPulseWorkerChangeKind.Delete ||
                    !rows.Any(move => move.Kind == MirrorPulseWorkerChangeKind.Move && move.Sequence < row.Sequence &&
                        move.PreviousRelativePath?.Replace('\\', '/') == incoming.RelativePath.Replace('\\', '/') &&
                        move.RelativePath.Replace('\\', '/') == path) ||
                    !await IsIsolatedBackupDeletionAsync(candidate, Path.Combine(Path.GetDirectoryName(file.RelativePath)!,
                        Path.GetFileName(path)), row.OperationId, tx.Operations, token).ConfigureAwait(false)) return false;
                continue;
            }
            displaced[item] = candidate;
        }
        var prior = await tx.Items.GetByItemIdAsync(save.OriginalItemId, token).ConfigureAwait(false);
        if (prior is null || prior.RemoteRevision != save.Revision || prior.Kind != CloudItemKind.File ||
            !prior.IsTombstone && prior.RelativePath != file.RelativePath) return false;
        // A previous save can leave its staging tombstone at the document path.
        // It has no name claim. Leave it intact and require the full current chain below.
        if (target is not null && target.ItemId != prior.ItemId && !displaced.ContainsKey(target.ItemId) &&
            !await IsSettledLocalTombstoneAsync(target, file.RelativePath, tx.Operations, token).ConfigureAwait(false)) return false;
        var source = rows.LastOrDefault(r => r.Kind == MirrorPulseWorkerChangeKind.Create &&
            r.Sequence < incoming.Sequence && r.RelativePath == incoming.PreviousRelativePath);
        string stage = Path.Combine(Path.GetDirectoryName(file.RelativePath)!, Path.GetFileName(incoming.PreviousRelativePath!));
        if (source is null)
        {
            // A reused scratch name may emit only an unbound write and rename.
            // Never transfer the retired identity or authorize a remote deletion.
            if (incoming.ItemId is not null ||
                !rows.Any(r => r.Kind == MirrorPulseWorkerChangeKind.ContentUpdate && r.ItemId is null &&
                    r.Sequence < incoming.Sequence && r.RelativePath == incoming.PreviousRelativePath) ||
                await tx.Items.GetByRelativePathAsync(stage, token).ConfigureAwait(false) is not { } retired ||
                !await IsSettledLocalTombstoneAsync(retired, stage, tx.Operations, token).ConfigureAwait(false)) return false;
        }
        else if (source.ItemId is not { } sourceId || !displaced.TryGetValue(sourceId, out var final) ||
            incoming.ItemId is { } mapped && mapped != sourceId ||
            final.LocalFileId is { } local && local != index ||
            final.RelativePath != file.RelativePath && final.RelativePath != stage) return false;
        if (!replay)
        {
            await _catalog.RecordObservedSaveAsync(intent, save, token).ConfigureAwait(false);
            if (CoalescingCheckpoint is not null)
                await CoalescingCheckpoint(MirrorPulseJournalCoalescingCheckpoint.AfterSaveReceipt, token).ConfigureAwait(false);
        }
        displaced[prior.ItemId] = prior;
        foreach (var row in displaced.Values.Where(r => !r.IsTombstone))
            await tx.Items.UpsertAsync(new CloudItemState(row.ItemId, row.RemoteId, row.RelativePath, row.Kind,
                row.RemoteRevision, row.LocalFileId, true, row.UpdatedAt), token).ConfigureAwait(false);
        await tx.Items.UpsertAsync(new CloudItemState(save.ReplacementItemId, "local:" + save.ReplacementItemId.ToString("N"),
            file.RelativePath, CloudItemKind.File, null, index, false, DateTimeOffset.UtcNow), token).ConfigureAwait(false);
        await tx.CommitAsync(token).ConfigureAwait(false);
        if (CoalescingCheckpoint is not null)
            await CoalescingCheckpoint(MirrorPulseJournalCoalescingCheckpoint.AfterSaveProjection, token).ConfigureAwait(false);
        return true;
    }

    private static bool IsLocalFileTombstone(CloudItemState target, string path) =>
        target is { IsTombstone: true, Kind: CloudItemKind.File, RemoteRevision: null } &&
        target.ItemId != Guid.Empty && target.RelativePath == path && target.RemoteId == "local:" + target.ItemId.ToString("N");

    internal static async ValueTask<bool> IsIsolatedBackupDeletionAsync(CloudItemState target, string path,
        Guid deletion, ICloudOperationJournal journal, CancellationToken token) =>
        IsLocalFileTombstone(target, path) &&
        await journal.ListByItemIdAsync(target.ItemId, 2, token).ConfigureAwait(false) is
            [{ Kind: CloudStateOperationKind.Delete, OperationId: var id }] && id == deletion;

    internal static async ValueTask<bool> IsSettledLocalTombstoneAsync(CloudItemState target, string path,
        ICloudOperationJournal journal, CancellationToken token) =>
        IsLocalFileTombstone(target, path) &&
        (await journal.ListByItemIdAsync(target.ItemId, 1, token).ConfigureAwait(false)).Count == 0;
}
