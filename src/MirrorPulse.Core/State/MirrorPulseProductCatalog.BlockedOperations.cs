using System.Globalization;
using MirrorPulse.Core.Contracts;

namespace MirrorPulse.Core.State;

public enum MirrorPulseLocalOperationBlockReason
{
    RootReconciliationRequired, UnregisteredPath, CrossRootMove, InvalidMove,
    UnsupportedDirectoryCreate, UnsupportedMetadataChange, UnsupportedChangeKind, RequestIdentityMismatch,
    IncompleteLocalContent, UnsupportedRescanDirectoryDeletion,
    MissingUploadBinding, UnsupportedDurableDirectoryMove, LocalDeletionReviewRequired, NamespaceIdentityReviewRequired, UnregisteredFileRemoved,
    LocalReplacementConflict,
}

public sealed record MirrorPulseBlockedLocalOperation(Guid OperationId, InstanceId? InstanceId,
    string RelativePath, MirrorPulseLocalOperationBlockReason Reason, DateTimeOffset ObservedAt);

public sealed record BlockedOperationPage(IReadOnlyList<MirrorPulseBlockedLocalOperation> Items, long Total, string? NextCursor);

public sealed partial class MirrorPulseProductCatalog
{
    // Unsupported metadata and verified loose-file removal are local history.
    // This check is only for disconnect. The drained feed must independently prove
    // that no original (including an unacknowledged metadata observation) remains.
    public async Task<bool> HasDisconnectBlockerAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT EXISTS(SELECT 1 FROM blocked_local_operations
                    WHERE reason NOT IN ($metadata, $removed) OR instance_id IS NULL);
                """;
            command.Parameters.AddWithValue("$metadata", (int)MirrorPulseLocalOperationBlockReason.UnsupportedMetadataChange);
            command.Parameters.AddWithValue("$removed", (int)MirrorPulseLocalOperationBlockReason.UnregisteredFileRemoved);
            return Convert.ToInt64(await command.ExecuteScalarAsync(token).ConfigureAwait(false), CultureInfo.InvariantCulture) != 0;
        }
        finally { _gate.Release(); }
    }

    public async Task SaveBlockedLocalOperationAsync(MirrorPulseBlockedLocalOperation operation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (operation.OperationId == Guid.Empty) throw new ArgumentException("The operation ID must not be empty.", nameof(operation));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed(); using var transaction = _connection.BeginTransaction();
            if (operation.Reason is MirrorPulseLocalOperationBlockReason.RootReconciliationRequired or MirrorPulseLocalOperationBlockReason.RequestIdentityMismatch)
            {
                MirrorPulseRootLabelJournalAcknowledgement? original = null;
                try { original = await ReadRootLabelJournalCoreAsync(operation.OperationId, transaction, cancellationToken).ConfigureAwait(false); }
                catch (InvalidDataException) { } // Damage cannot supply a completed ACK receipt or repair its owner.
                if (original?.AcknowledgedAt is not null) { transaction.Commit(); return; }
            }
            await StoreBlockedRowAsync(operation, transaction, cancellationToken).ConfigureAwait(false);
            transaction.Commit();
        }
        finally { _gate.Release(); }
    }

    internal async Task SaveUnsupportedMetadataAsync(IReadOnlyList<MirrorPulseBlockedLocalOperation> rows, CancellationToken token)
    {
        if (rows.Count is < 1 or > 32 || rows.Any(row => row.OperationId == Guid.Empty || row.InstanceId is null ||
            row.Reason != MirrorPulseLocalOperationBlockReason.UnsupportedMetadataChange))
            throw new ArgumentException("A bounded batch of metadata observations is required.", nameof(rows));
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            using var tx = _connection.BeginTransaction();
            foreach (var row in rows)
                await StoreBlockedRowAsync(row, tx, token).ConfigureAwait(false);
            tx.Commit();
        }
        finally { _gate.Release(); }
    }

    private async Task StoreBlockedRowAsync(MirrorPulseBlockedLocalOperation operation,
        Microsoft.Data.Sqlite.SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = _connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO blocked_local_operations (operation_id, instance_id, relative_path, reason, observed_utc)
            VALUES ($operation, $instance, $path, $reason, $observed)
            ON CONFLICT(operation_id) DO UPDATE SET instance_id=excluded.instance_id,
                relative_path=excluded.relative_path, reason=excluded.reason,
                observed_utc=CASE WHEN excluded.reason IN ($identity, $replacement)
                    THEN MAX(blocked_local_operations.observed_utc, excluded.observed_utc)
                    ELSE blocked_local_operations.observed_utc END
            WHERE blocked_local_operations.reason NOT IN ($review, $removed)
                AND (blocked_local_operations.reason <> $replacement OR
                    (excluded.reason=$replacement AND excluded.instance_id=blocked_local_operations.instance_id
                     AND excluded.relative_path=blocked_local_operations.relative_path));
            """;
        command.Parameters.AddWithValue("$operation", operation.OperationId.ToString("D"));
        command.Parameters.AddWithValue("$instance", (object?)operation.InstanceId?.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("$path", operation.RelativePath);
        command.Parameters.AddWithValue("$reason", (int)operation.Reason);
        command.Parameters.AddWithValue("$removed", (int)MirrorPulseLocalOperationBlockReason.UnregisteredFileRemoved);
        command.Parameters.AddWithValue("$review", (int)MirrorPulseLocalOperationBlockReason.LocalDeletionReviewRequired);
        command.Parameters.AddWithValue("$replacement", (int)MirrorPulseLocalOperationBlockReason.LocalReplacementConflict);
        command.Parameters.AddWithValue("$identity", (int)MirrorPulseLocalOperationBlockReason.NamespaceIdentityReviewRequired);
        command.Parameters.AddWithValue("$observed", operation.ObservedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<MirrorPulseBlockedLocalOperation>> ReadBlockedLocalOperationsAsync(
        CancellationToken cancellationToken = default)
    {
        var rows = new List<MirrorPulseBlockedLocalOperation>();
        string? after = null;
        do
        {
            var page = await ReadBlockedPageAsync(100, after, cancellationToken).ConfigureAwait(false);
            rows.AddRange(page.Items);
            after = page.NextCursor;
        } while (after is not null);
        return rows.AsReadOnly();
    }

    public async Task<BlockedOperationPage> ReadBlockedPageAsync(int limit, string? cursor, CancellationToken token, bool actionableOnly = false)
    {
        if (limit is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(limit));
        string observed = string.Empty, key = string.Empty;
        if (cursor is not null)
        {
            if (cursor.Length != 51 ||
                !long.TryParse(cursor.AsSpan(0, 19), NumberStyles.None, CultureInfo.InvariantCulture, out long ticks) ||
                ticks > DateTimeOffset.MaxValue.Ticks || !Guid.TryParseExact(cursor.AsSpan(19), "N", out Guid id) || id == Guid.Empty)
                throw new ArgumentException("Invalid blocked operation cursor.", nameof(cursor));
            observed = new DateTimeOffset(ticks, TimeSpan.Zero).ToString("O", CultureInfo.InvariantCulture);
            key = id.ToString("D");
        }
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            using var transaction = _connection.BeginTransaction(deferred: true);
            using var command = _connection.CreateCommand();
            command.Transaction = transaction;
            // Keep historical outcomes available to diagnostics, but do not count
            // settled observations as outstanding user actions on the status page.
            const string include = "($all OR instance_id IS NULL OR reason NOT IN ($metadata, $removed))";
            command.Parameters.AddWithValue("$all", !actionableOnly);
            command.Parameters.AddWithValue("$metadata", (int)MirrorPulseLocalOperationBlockReason.UnsupportedMetadataChange);
            command.Parameters.AddWithValue("$removed", (int)MirrorPulseLocalOperationBlockReason.UnregisteredFileRemoved);
            command.CommandText = "SELECT COUNT(*) FROM blocked_local_operations WHERE " + include;
            long total = Convert.ToInt64(await command.ExecuteScalarAsync(token).ConfigureAwait(false), CultureInfo.InvariantCulture);
            command.CommandText = $"""
                SELECT operation_id, instance_id, relative_path, reason, observed_utc FROM blocked_local_operations
                WHERE {include} AND (observed_utc, operation_id) > ($after, $key)
                ORDER BY observed_utc, operation_id LIMIT $take;
                """;
            command.Parameters.AddWithValue("$after", observed);
            command.Parameters.AddWithValue("$key", key);
            command.Parameters.AddWithValue("$take", limit + 1);
            var result = new List<MirrorPulseBlockedLocalOperation>(limit);
            string? next = null;
            await using (var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false))
                {
                    if (result.Count == limit)
                    {
                        var last = result[^1];
                        next = last.ObservedAt.UtcTicks.ToString("D19", CultureInfo.InvariantCulture) + last.OperationId.ToString("N");
                        break;
                    }
                    result.Add(new(Guid.Parse(reader.GetString(0)), reader.IsDBNull(1) ? null : InstanceId.Parse(reader.GetString(1)),
                        reader.GetString(2), (MirrorPulseLocalOperationBlockReason)reader.GetInt32(3),
                        DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture)));
                }
            }
            transaction.Commit();
            return new(result.AsReadOnly(), total, next);
        }
        finally { _gate.Release(); }
    }

    internal async Task<bool> HasUnassignedNamespaceReviewAsync(Guid id, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await using var query = _connection.CreateCommand();
            query.CommandText = "SELECT 1 FROM blocked_local_operations WHERE operation_id=$id AND instance_id IS NULL AND reason=$review;";
            query.Parameters.AddWithValue("$id", id.ToString("D"));
            query.Parameters.AddWithValue("$review", (int)MirrorPulseLocalOperationBlockReason.NamespaceIdentityReviewRequired);
            return await query.ExecuteScalarAsync(token).ConfigureAwait(false) is not null;
        }
        finally { _gate.Release(); }
    }

    internal async Task<HashSet<Guid>> ReadReplacementReviewIdsAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await using var query = _connection.CreateCommand();
            query.CommandText = "SELECT operation_id FROM blocked_local_operations WHERE reason=$reason;";
            query.Parameters.AddWithValue("$reason", (int)MirrorPulseLocalOperationBlockReason.LocalReplacementConflict);
            var ids = new HashSet<Guid>();
            await using var reader = await query.ExecuteReaderAsync(token).ConfigureAwait(false);
            while (await reader.ReadAsync(token).ConfigureAwait(false)) ids.Add(Guid.Parse(reader.GetString(0)));
            return ids;
        }
        finally { _gate.Release(); }
    }

    internal Task<bool> CompleteVerifiedReplacementAsync(MirrorPulseBlockedLocalOperation review, CancellationToken token) =>
        DeletePathReviewAsync(review, MirrorPulseLocalOperationBlockReason.LocalReplacementConflict, token);

    // A rescan uses a stable path key, not the change feed operation ID.
    // Never erase another instance, a later review or an independent deletion decision.
    internal Task<bool> CompletePathReviewAsync(MirrorPulseBlockedLocalOperation review, CancellationToken token) =>
        DeletePathReviewAsync(review, MirrorPulseLocalOperationBlockReason.NamespaceIdentityReviewRequired, token);

    private async Task<bool> DeletePathReviewAsync(MirrorPulseBlockedLocalOperation review,
        MirrorPulseLocalOperationBlockReason reason, CancellationToken token)
    {
        if (review.InstanceId is null || review.Reason != reason)
            return false;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await using var command = _connection.CreateCommand();
            command.CommandText = """
                DELETE FROM blocked_local_operations
                WHERE operation_id=$id AND instance_id=$instance AND relative_path=$path
                    AND reason=$reason AND observed_utc <= $verified;
                """;
            command.Parameters.AddWithValue("$id", review.OperationId.ToString("D"));
            command.Parameters.AddWithValue("$instance", review.InstanceId.ToString());
            command.Parameters.AddWithValue("$path", review.RelativePath);
            command.Parameters.AddWithValue("$reason", (int)review.Reason);
            command.Parameters.AddWithValue("$verified", review.ObservedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            return await command.ExecuteNonQueryAsync(token).ConfigureAwait(false) == 1;
        }
        finally { _gate.Release(); }
    }

    public async Task ClearBlockedLocalOperationAsync(Guid operationId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await using var command = _connection.CreateCommand();
            // Automatic readmission clears transient failures only. A new scan,
            // reconnect or restart never supplies the missing deletion decision.
            command.CommandText = "DELETE FROM blocked_local_operations WHERE operation_id=$operation AND reason NOT IN ($review, $removed, $replacement);";
            command.Parameters.AddWithValue("$replacement", (int)MirrorPulseLocalOperationBlockReason.LocalReplacementConflict);
            command.Parameters.AddWithValue("$removed", (int)MirrorPulseLocalOperationBlockReason.UnregisteredFileRemoved);
            command.Parameters.AddWithValue("$review", (int)MirrorPulseLocalOperationBlockReason.LocalDeletionReviewRequired);
            command.Parameters.AddWithValue("$operation", operationId.ToString("D"));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
}
