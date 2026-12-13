using Microsoft.Data.Sqlite;

namespace MirrorPulse.Core.State;

public sealed partial class MirrorPulseProductCatalog
{
    public static readonly TimeSpan ConflictReminderDelay = TimeSpan.FromHours(1);

    public async Task<IReadOnlyList<(Guid Id, string Stamp)>> ReadDueConflictRemindersAsync(DateTimeOffset now, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await using var query = _connection.CreateCommand();
            query.CommandText = """
                SELECT conflict_id,snoozed_utc FROM notification_snoozes
                WHERE snoozed_utc <= $cutoff ORDER BY snoozed_utc,conflict_id LIMIT 32;
                """;
            query.Parameters.AddWithValue("$cutoff", (now.ToUniversalTime() - ConflictReminderDelay).ToString("O",
                System.Globalization.CultureInfo.InvariantCulture));
            await using var reader = await query.ExecuteReaderAsync(token).ConfigureAwait(false);
            var due = new List<(Guid, string)>();
            while (await reader.ReadAsync(token).ConfigureAwait(false)) due.Add((Guid.Parse(reader.GetString(0)), reader.GetString(1)));
            return due;
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> CompleteReminderAsync(Guid id, string stamp, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await using var command = _connection.CreateCommand();
            command.CommandText = "DELETE FROM notification_snoozes WHERE conflict_id=$id AND snoozed_utc=$stamp;";
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.Parameters.AddWithValue("$stamp", stamp);
            return await command.ExecuteNonQueryAsync(token).ConfigureAwait(false) == 1;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Persists whether a pending conflict should stop interrupting the user.</summary>
    public async Task SetConflictSnoozedAsync(
        Guid conflictId,
        bool snoozed,
        CancellationToken cancellationToken = default)
    {
        if (conflictId == Guid.Empty)
        {
            throw new ArgumentException("The conflict ID cannot be empty.", nameof(conflictId));
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await using SqliteCommand command = _connection.CreateCommand();
            command.CommandText = snoozed
                ? """
                    INSERT INTO notification_snoozes (conflict_id, snoozed_utc)
                    VALUES ($id, $at) ON CONFLICT(conflict_id) DO UPDATE SET snoozed_utc=excluded.snoozed_utc;
                    """
                : "DELETE FROM notification_snoozes WHERE conflict_id = $id;";
            command.Parameters.AddWithValue("$id", conflictId.ToString("D"));
            if (snoozed)
            {
                command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O",
                    System.Globalization.CultureInfo.InvariantCulture));
            }

            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> IsConflictSnoozedAsync(Guid id, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await using var query = _connection.CreateCommand();
            query.CommandText = "SELECT 1 FROM notification_snoozes WHERE conflict_id=$id;";
            query.Parameters.AddWithValue("$id", id.ToString("D"));
            return await query.ExecuteScalarAsync(token).ConfigureAwait(false) is not null;
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlySet<Guid>> ReadSnoozedConflictIdsAsync(
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await using SqliteCommand query = _connection.CreateCommand();
            query.CommandText = "SELECT conflict_id FROM notification_snoozes;";
            await using SqliteDataReader reader = await query.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            var ids = new HashSet<Guid>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                ids.Add(Guid.Parse(reader.GetString(0)));
            }

            return ids;
        }
        finally
        {
            _gate.Release();
        }
    }
}
