using MirrorPulse.Core.Conflicts;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.Core.State;

public sealed partial class MirrorPulseProductCatalog
{
    // Only a submitted, exact original can pass the pending-conflict fence.
    // A coalesced plan has its own authorization and acknowledgement protocol.
    public async Task<ConflictRequestEntry?> ReadSingleUploadRetryAsync(Guid operation, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            using var transaction = _connection.BeginTransaction(deferred: true);
            await using var query = _connection.CreateCommand();
            query.Transaction = transaction;
            query.CommandText = ConflictRequestSelect + " " + """
                 WHERE conflict_id=$id AND state='submitted'
                    AND NOT EXISTS(SELECT 1 FROM journal_coalescing_members WHERE operation_id=$id)
                    AND NOT EXISTS(SELECT 1 FROM upload_conflicts WHERE change_id=$id AND conflict_id<>$id AND status=0)
                    AND EXISTS(SELECT 1 FROM user_commands u WHERE u.command_id=conflict_requests.command_id
                        AND u.target_id=$id AND u.action IN ('keeplocal','retry') AND u.state='pending');
                """;
            query.Parameters.AddWithValue("$id", operation.ToString("D"));
            ConflictRequestEntry entry;
            await using (var reader = await query.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                entry = DecodeConflictRequest(reader);
            }
            var original = entry.Intent.Original;
            if (original.Source != MirrorPulseConflictSource.Upload || original.ChangeId != operation.ToString("D") ||
                entry.Intent.Request.Action is not (MirrorPulseConflictAction.KeepLocal or MirrorPulseConflictAction.Retry) ||
                original != await FindPendingConflictCoreAsync(operation, transaction, token).ConfigureAwait(false))
                return null;
            transaction.Commit();
            return entry;
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> BlocksJournalUploadAsync(Guid operation, CancellationToken token) =>
        await HasPendingUploadConflictAsync(operation, token).ConfigureAwait(false) &&
        await ReadSingleUploadRetryAsync(operation, token).ConfigureAwait(false) is null;

    public async Task<bool> SettleSingleUploadRetryAsync(ConflictRequestEntry entry, MirrorPulseConflictRecord? rejection,
        CancellationToken token)
    {
        var original = entry.Intent.Original;
        if (entry.State != "submitted" || original.Source != MirrorPulseConflictSource.Upload ||
            original.ChangeId != original.ConflictId.ToString("D") ||
            entry.Intent.Request.Action is not (MirrorPulseConflictAction.KeepLocal or MirrorPulseConflictAction.Retry))
            return false;
        if (rejection is not null && (rejection.ConflictId != original.ConflictId || rejection.InstanceId != original.InstanceId ||
            rejection.RelativePath != original.RelativePath || rejection.ChangeId != original.ChangeId ||
            rejection.Source != original.Source || !rejection.IsPending))
            throw new InvalidDataException("A retry rejection belongs to another original.");
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            using var transaction = _connection.BeginTransaction();
            if (await FindConflictRequestCoreAsync(entry.CommandId, transaction, token).ConfigureAwait(false) != entry ||
                await FindPendingConflictCoreAsync(original.ConflictId, transaction, token).ConfigureAwait(false) != original)
                return false;
            if (rejection is null)
            {
                var mutation = await ReadMutationCoreAsync(original.ConflictId, token, transaction).ConfigureAwait(false);
                if (mutation is not { State: MirrorPulseMutationState.Acknowledged, Intent.Origin: MirrorPulseMutationOrigin.Journal } ||
                    mutation.Intent.InstanceId != original.InstanceId) return false;
            }
            await using var update = _connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE user_commands SET state=$state WHERE command_id=$command AND target_id=$id
                  AND action=$action AND state='pending'
                  AND NOT EXISTS(SELECT 1 FROM journal_coalescing_members WHERE operation_id=$id);
                """;
            update.Parameters.AddWithValue("$command", entry.CommandId.ToString("D"));
            update.Parameters.AddWithValue("$id", original.ChangeId);
            update.Parameters.AddWithValue("$action", entry.ReceiptAction);
            update.Parameters.AddWithValue("$state", rejection is null ? "resolved" : "failed");
            if (await update.ExecuteNonQueryAsync(token).ConfigureAwait(false) != 1) return false;
            update.CommandText = """
                UPDATE upload_conflicts SET status=$status, local_revision=$local, remote_revision=$remote
                WHERE conflict_id=$id AND status=0 AND change_id=$id;
                """;
            update.Parameters.AddWithValue("$status", (int)(rejection is null ? MirrorPulseConflictStatus.Resolved : MirrorPulseConflictStatus.Pending));
            update.Parameters.AddWithValue("$local", (object?)original.LocalRevision ?? DBNull.Value);
            update.Parameters.AddWithValue("$remote", (object?)(rejection ?? original).RemoteRevision ?? DBNull.Value);
            if (await update.ExecuteNonQueryAsync(token).ConfigureAwait(false) != 1) throw new InvalidDataException("The retry lost its conflict.");
            transaction.Commit();
            return true;
        }
        finally { _gate.Release(); }
    }
}
