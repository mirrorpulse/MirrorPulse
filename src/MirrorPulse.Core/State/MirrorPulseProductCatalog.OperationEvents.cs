using Microsoft.Data.Sqlite;

namespace MirrorPulse.Core.State;

public sealed record OperationEvent(long Cursor, string State);
public sealed record OperationEventPage(bool Reset, IReadOnlyList<OperationEvent> Events);

public sealed partial class MirrorPulseProductCatalog
{
    // Record transitions in the writer's own transaction, including effect-specific
    // SQL updates. A conflict request owns its public state even when an underlying
    // receipt with the same ID exists.
    private static async Task CreateOperationEventsAsync(SqliteConnection connection, CancellationToken token)
    {
        using var transaction = connection.BeginTransaction();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS operation_events(
                command_id TEXT NOT NULL, cursor INTEGER NOT NULL, state TEXT NOT NULL,
                PRIMARY KEY(command_id,cursor)) WITHOUT ROWID;
            INSERT OR IGNORE INTO operation_events
                SELECT command_id,1,state FROM conflict_requests;
            INSERT OR IGNORE INTO operation_events
                SELECT command_id,1,state FROM user_commands;
            CREATE TRIGGER IF NOT EXISTS operation_events_trim AFTER INSERT ON operation_events
            BEGIN
                DELETE FROM operation_events WHERE command_id=NEW.command_id AND cursor<=NEW.cursor-16;
            END;
            """;
        await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        foreach (string table in new[] { "user_commands", "conflict_requests" })
        {
            string visible = table == "user_commands"
                ? "NOT EXISTS(SELECT 1 FROM conflict_requests WHERE command_id=NEW.command_id)" : "1";
            command.CommandText = $"""
                CREATE TRIGGER IF NOT EXISTS operation_{table}_admitted AFTER INSERT ON {table}
                WHEN {visible}
                BEGIN
                    INSERT INTO operation_events VALUES(NEW.command_id,1,NEW.state);
                END;
                CREATE TRIGGER IF NOT EXISTS operation_{table}_changed AFTER UPDATE OF state ON {table}
                WHEN OLD.state<>NEW.state AND {visible}
                BEGIN
                    INSERT INTO operation_events SELECT NEW.command_id,COALESCE(MAX(cursor),0)+1,NEW.state
                        FROM operation_events WHERE command_id=NEW.command_id;
                END;
                """;
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }
        command.CommandText = "PRAGMA user_version=124;";
        await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        transaction.Commit();
    }

    public async Task<OperationEventPage> ReadOperationEventsAsync(Guid id, long after,
        CancellationToken token = default)
    {
        if (id == Guid.Empty || after < 0) throw new ArgumentException("Invalid operation cursor.");
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await using var query = _connection.CreateCommand();
            query.CommandText = "SELECT cursor,state FROM operation_events WHERE command_id=$id ORDER BY cursor;";
            query.Parameters.AddWithValue("$id", id.ToString("D"));
            await using var reader = await query.ExecuteReaderAsync(token).ConfigureAwait(false);
            var events = new List<OperationEvent>();
            while (await reader.ReadAsync(token).ConfigureAwait(false))
                events.Add(new(reader.GetInt64(0), reader.GetString(1)));
            if (events.Count == 0) throw new FileNotFoundException("The operation was not found.");
            if (after > events[^1].Cursor) throw new ArgumentException("The operation cursor is ahead of the Host.");
            return new(after < events[0].Cursor - 1, events.FindAll(item => item.Cursor > after));
        }
        finally { _gate.Release(); }
    }
}
