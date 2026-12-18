using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using MirrorPulse.Core.Conflicts;

namespace MirrorPulse.Core.State;

public sealed record ConflictRequest(Guid CommandId, Guid ConflictId, MirrorPulseConflictAction Action,
    MirrorPulseConflictPreservedSide? Side = null, string? Destination = null);

public sealed class ConflictSnapshotChangedException() : InvalidOperationException("ConflictSnapshotChanged");

public sealed record ConflictRequestIntent(ConflictRequest Request, MirrorPulseConflictRecord Original);
public sealed record ConflictRequestEntry(long Sequence, ConflictRequestIntent Intent, string State,
    string? PreservedPath, string? ErrorCode)
{
    public Guid CommandId => Intent.Request.CommandId;
    // Keeping both with a local archive runs the protected remote-winner program.
    // Its immutable effect receipt still identifies KeepRemote. The public request
    // remains KeepBoth and retains its selected side and destination.
    internal string ReceiptAction => Intent.Original.Source == MirrorPulseConflictSource.Upload &&
        Intent.Request is { Action: MirrorPulseConflictAction.KeepBoth, Side: MirrorPulseConflictPreservedSide.Local }
        ? "keepremote" : Intent.Original.Source != MirrorPulseConflictSource.Upload &&
        Intent.Request.Action == MirrorPulseConflictAction.KeepBoth
        ? $"keep-both-{(Intent.Request.Side ?? MirrorPulseConflictPreservedSide.Local).ToString().ToLowerInvariant()}"
        : Intent.Request.Action.ToString().ToLowerInvariant();
    public bool Terminal => State is "resolved" or "cancelled" or "superseded" or "failed";
    public MirrorPulseConflictCommandResult Result => new(CommandId, Intent.Request.ConflictId,
        Terminal ? State : "pending", PreservedPath, ErrorCode);
}

public sealed partial class MirrorPulseProductCatalog
{
    // Separate durable admission from the effect-specific user_commands receipts.
    // A process exit between these commits must leave the original request replayable.
    private static async Task CreateConflictRequestsAsync(SqliteConnection connection, CancellationToken token)
    {
        using var transaction = connection.BeginTransaction();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS conflict_requests(
                sequence INTEGER PRIMARY KEY AUTOINCREMENT,
                command_id TEXT NOT NULL UNIQUE,
                conflict_id TEXT NOT NULL,
                payload BLOB NOT NULL, fingerprint BLOB NOT NULL,
                state TEXT NOT NULL CHECK(state IN ('queued','executing','submitted','resolved','cancelled','failed','superseded')),
                preserved_path TEXT, error_code TEXT);
            CREATE UNIQUE INDEX IF NOT EXISTS ix_conflict_requests_owner ON conflict_requests(conflict_id)
                WHERE state IN ('queued','executing','submitted');
            CREATE INDEX IF NOT EXISTS ix_conflict_requests_history ON conflict_requests(conflict_id,sequence DESC);
            CREATE INDEX IF NOT EXISTS ix_conflict_requests_replay ON conflict_requests(sequence)
                WHERE state IN ('queued','executing','submitted');
            PRAGMA user_version=123;
            """;
        await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        transaction.Commit();
    }

    private async Task<MirrorPulseConflictRecord?> FindPendingConflictCoreAsync(Guid id,
        SqliteTransaction transaction, CancellationToken token)
    {
        MirrorPulseConflictRecord? selected = null;
        foreach (int family in new[] { 0, 1 })
        {
            var rows = await ReadConflictPageRangeAsync(family, 1, null, "conflict_id=$id AND ",
                transaction, token, conflictId: id).ConfigureAwait(false);
            if (rows.Count == 0) continue;
            if (selected is not null) throw new InvalidDataException("The conflict identity is ambiguous.");
            selected = rows[0].Record;
        }
        return selected;
    }

    public async Task<MirrorPulseConflictRecord?> FindPendingConflictAsync(Guid id, CancellationToken token = default)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            using var transaction = _connection.BeginTransaction(deferred: true);
            var result = await FindPendingConflictCoreAsync(id, transaction, token).ConfigureAwait(false);
            transaction.Commit();
            return result;
        }
        finally { _gate.Release(); }
    }

    public static string ConflictSnapshot(MirrorPulseConflictRecord conflict) =>
        Convert.ToHexString(SHA256.HashData(RemoteActionPayload(conflict)));

    public Task<ConflictRequestEntry> EnqueueConflictRequestAsync(ConflictRequest request, CancellationToken token = default) =>
        EnqueueObservedConflictAsync(request, null, token);

    public async Task<ConflictRequestEntry> EnqueueObservedConflictAsync(ConflictRequest request, string? expectedSnapshot,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.CommandId == Guid.Empty || request.ConflictId == Guid.Empty || !Enum.IsDefined(request.Action) ||
            request.Action == MirrorPulseConflictAction.Defer || request.Side is { } side && !Enum.IsDefined(side) ||
            request.Action != MirrorPulseConflictAction.KeepBoth && (request.Side is not null || request.Destination is not null))
            throw new ArgumentException("Invalid conflict command.");
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            using var transaction = _connection.BeginTransaction();
            var replay = await FindConflictRequestCoreAsync(request.CommandId, transaction, token).ConfigureAwait(false);
            if (replay is not null)
            {
                if (replay.Intent.Request != request) throw new InvalidDataException("The operation ID already identifies another choice.");
                if (expectedSnapshot is not null && ConflictSnapshot(replay.Intent.Original) != expectedSnapshot)
                    throw new ConflictSnapshotChangedException();
                transaction.Commit();
                return replay;
            }
            await using var command = _connection.CreateCommand();
            command.Transaction = transaction;
            command.Parameters.AddWithValue("$id", request.CommandId.ToString("D"));
            command.Parameters.AddWithValue("$conflict", request.ConflictId.ToString("D"));
            command.CommandText = """
                SELECT 1 FROM conflict_requests WHERE conflict_id=$conflict AND state IN ('queued','executing','submitted')
                UNION ALL SELECT 1 FROM user_commands WHERE command_id=$id LIMIT 1;
                """;
            if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is not null) throw new ConflictChoiceBusyException();
            var original = await FindPendingConflictCoreAsync(request.ConflictId, transaction, token).ConfigureAwait(false)
                ?? throw (expectedSnapshot is null
                    ? (Exception)new FileNotFoundException("The pending conflict was not found.")
                    : new ConflictSnapshotChangedException());
            // Compare inside the same write transaction as admission. A UI preview alone
            // cannot prevent a change between the user's decision and queue insertion.
            if (expectedSnapshot is not null && ConflictSnapshot(original) != expectedSnapshot)
                throw new ConflictSnapshotChangedException();
            var intent = new ConflictRequestIntent(request, original);
            var payload = RemoteActionPayload(intent);
            command.CommandText = """
                INSERT INTO conflict_requests(command_id,conflict_id,payload,fingerprint,state)
                VALUES($id,$conflict,$payload,$hash,'queued') RETURNING sequence;
                """;
            command.Parameters.AddWithValue("$payload", payload);
            command.Parameters.AddWithValue("$hash", SHA256.HashData(payload));
            var sequence = (long)(await command.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            transaction.Commit();
            return new(sequence, intent, "queued", null, null);
        }
        finally { _gate.Release(); }
    }

    private const string ConflictRequestSelect = """
        SELECT sequence,command_id,conflict_id,payload,fingerprint,state,preserved_path,error_code FROM conflict_requests
        """;

    private static ConflictRequestEntry DecodeConflictRequest(SqliteDataReader reader)
    {
        var value = DecodeRemoteActionPayload<ConflictRequestIntent>((byte[])reader[3], (byte[])reader[4]);
        if (value.Request.CommandId.ToString("D") != reader.GetString(1) ||
            value.Request.ConflictId.ToString("D") != reader.GetString(2) || value.Request.ConflictId != value.Original.ConflictId)
            throw new InvalidDataException("The conflict request lost its original identity.");
        return new(reader.GetInt64(0), value, reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7));
    }

    private async Task<ConflictRequestEntry?> FindConflictRequestCoreAsync(Guid id, SqliteTransaction? transaction, CancellationToken token)
    {
        await using var query = _connection.CreateCommand();
        query.Transaction = transaction;
        query.CommandText = ConflictRequestSelect + " WHERE command_id=$id;";
        query.Parameters.AddWithValue("$id", id.ToString("D"));
        await using var reader = await query.ExecuteReaderAsync(token).ConfigureAwait(false);
        return await reader.ReadAsync(token).ConfigureAwait(false) ? DecodeConflictRequest(reader) : null;
    }

    public async Task<(IReadOnlyList<ConflictRequestEntry> Items, string? NextCursor)> ReadConflictHistoryAsync(
        int limit, string? cursor, CancellationToken token = default)
    {
        if (limit is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(limit));
        long before = long.MaxValue;
        if (cursor is not null && (cursor.Length is < 3 or > 21 || !cursor.StartsWith("h:", StringComparison.Ordinal) ||
            !long.TryParse(cursor.AsSpan(2), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out before) ||
            before <= 0 || cursor != FormattableString.Invariant($"h:{before}")))
            throw new ArgumentException("Invalid operation history cursor.", nameof(cursor));
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await using var query = _connection.CreateCommand();
            query.CommandText = ConflictRequestSelect + " WHERE sequence<$before ORDER BY sequence DESC LIMIT $count;";
            query.Parameters.AddWithValue("$before", before);
            query.Parameters.AddWithValue("$count", limit + 1);
            await using var reader = await query.ExecuteReaderAsync(token).ConfigureAwait(false);
            var rows = new List<ConflictRequestEntry>();
            while (await reader.ReadAsync(token).ConfigureAwait(false))
            {
                if (rows.Count == limit) return (rows, FormattableString.Invariant($"h:{rows[^1].Sequence}"));
                rows.Add(DecodeConflictRequest(reader));
            }
            return (rows, null);
        }
        finally { _gate.Release(); }
    }

    public async Task<ConflictRequestEntry?> ReadLatestConflictRequestAsync(Guid conflictId, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await using var query = _connection.CreateCommand();
            query.CommandText = ConflictRequestSelect + " WHERE conflict_id=$id ORDER BY sequence DESC LIMIT 1;";
            query.Parameters.AddWithValue("$id", conflictId.ToString("D"));
            await using var reader = await query.ExecuteReaderAsync(token).ConfigureAwait(false);
            return await reader.ReadAsync(token).ConfigureAwait(false) ? DecodeConflictRequest(reader) : null;
        }
        finally { _gate.Release(); }
    }

    public async Task<ConflictRequestEntry?> ReadConflictRequestAsync(Guid id, CancellationToken token = default)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            return await FindConflictRequestCoreAsync(id, null, token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<ConflictRequestEntry>> ReadConflictRecoveryPageAsync(long after, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await using var query = _connection.CreateCommand();
            query.CommandText = ConflictRequestSelect +
                " WHERE state IN ('queued','executing','submitted') AND sequence>$after ORDER BY sequence LIMIT 32;";
            query.Parameters.AddWithValue("$after", after);
            await using var reader = await query.ExecuteReaderAsync(token).ConfigureAwait(false);
            var result = new List<ConflictRequestEntry>();
            while (await reader.ReadAsync(token).ConfigureAwait(false)) result.Add(DecodeConflictRequest(reader));
            return result;
        }
        finally { _gate.Release(); }
    }

    // A failed preparation can be retried with a new choice only if no
    // effect-specific owner was admitted. A retained program always recovers in place.
    internal async Task<bool> FailUnownedPreparationAsync(ConflictRequestEntry entry, CancellationToken token)
    {
        if (entry.State != "executing" || entry.Intent.Original.Source != MirrorPulseConflictSource.Upload) return false;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await using var command = _connection.CreateCommand();
            command.CommandText = """
                UPDATE conflict_requests SET state='failed',error_code='ConflictNotApplicable'
                WHERE command_id=$id AND sequence=$seq AND state='executing'
                  AND EXISTS(SELECT 1 FROM user_commands u WHERE u.command_id=$id AND u.action=$action
                        AND u.target_id=conflict_requests.conflict_id AND u.state='failed')
                  AND NOT EXISTS(SELECT 1 FROM conflict_keep_remote_preparations WHERE command_id=$id)
                  AND NOT EXISTS(SELECT 1 FROM conflict_keep_both WHERE command_id=$id)
                  AND NOT EXISTS(SELECT 1 FROM conflict_deletions WHERE command_id=$id)
                  AND NOT EXISTS(SELECT 1 FROM conflict_deletion_retries WHERE command_id=$id)
                  AND NOT EXISTS(SELECT 1 FROM conflict_local_removals WHERE command_id=$id)
                  AND NOT EXISTS(SELECT 1 FROM journal_coalescing_retries WHERE command_id=$id);
                """;
            command.Parameters.AddWithValue("$id", entry.CommandId.ToString("D"));
            command.Parameters.AddWithValue("$seq", entry.Sequence);
            command.Parameters.AddWithValue("$action", entry.ReceiptAction);
            return await command.ExecuteNonQueryAsync(token).ConfigureAwait(false) == 1;
        }
        finally { _gate.Release(); }
    }

    internal async Task<ConflictRequestEntry> AdvanceConflictRequestAsync(ConflictRequestEntry expected, string next,
        string? path, string? error, CancellationToken token)
    {
        if ((expected.State, next) is not (("queued", "executing" or "cancelled") or
            ("executing", "submitted" or "resolved" or "failed" or "executing" or "superseded") or
            ("submitted", "resolved" or "failed" or "superseded" or "submitted")))
            throw new InvalidOperationException("Invalid conflict command transition.");
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            using var transaction = _connection.BeginTransaction();
            await using var update = _connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE conflict_requests SET state=$next,preserved_path=COALESCE($path,preserved_path),error_code=$error
                WHERE command_id=$id AND state=$old AND sequence=$sequence
                  AND ($next<>'resolved' OR EXISTS(SELECT 1 FROM user_commands u WHERE u.command_id=$id
                       AND u.target_id=conflict_requests.conflict_id AND u.action=$action AND u.state='resolved'));
                """;
            update.Parameters.AddWithValue("$action", expected.ReceiptAction);
            update.Parameters.AddWithValue("$id", expected.CommandId.ToString("D"));
            update.Parameters.AddWithValue("$sequence", expected.Sequence);
            update.Parameters.AddWithValue("$old", expected.State);
            update.Parameters.AddWithValue("$next", next);
            update.Parameters.AddWithValue("$path", (object?)path ?? DBNull.Value);
            update.Parameters.AddWithValue("$error", (object?)error ?? DBNull.Value);
            int changed = await update.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            var entry = await FindConflictRequestCoreAsync(expected.CommandId, transaction, token).ConfigureAwait(false)
                ?? throw new InvalidDataException("The durable conflict command disappeared.");
            if (changed == 0 && entry.State == expected.State)
                throw new InvalidOperationException("The command has no matching terminal receipt.");
            transaction.Commit();
            return entry;
        }
        finally { _gate.Release(); }
    }
}
