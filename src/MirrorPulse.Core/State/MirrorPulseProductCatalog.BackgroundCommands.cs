using System.Security.Cryptography;

namespace MirrorPulse.Core.State;

public sealed partial class MirrorPulseProductCatalog
{
    // Host startup owns the catalog exclusively. Never re-submit a package path or
    // repeat a scan after process loss. The original ID remains queryable.
    public async Task InterruptBackgroundCommandsAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT command_id,digest FROM diagnostic_publications JOIN user_commands USING(command_id)
                WHERE state='running' AND action='diagnostics.collect';
                """;
            var publications = new List<(Guid Id, byte[] Digest)>();
            await using (var reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false))
                    publications.Add((Guid.Parse(reader.GetString(0)), (byte[])reader[1]));
            }
            foreach (var (id, digest) in publications)
            {
                try
                {
                    await using var archive = File.OpenRead(DiagnosticDestination(id));
                    byte[] actual = await SHA256.HashDataAsync(archive, token).ConfigureAwait(false);
                    if (!actual.AsSpan().SequenceEqual(digest)) continue;
                    command.CommandText = "UPDATE user_commands SET state='completed' WHERE command_id=$id AND state='running';";
                    command.Parameters.Clear();
                    command.Parameters.AddWithValue("$id", id.ToString("D"));
                    await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Unavailable or unproven publication remains interrupted.
                }
            }
            command.Parameters.Clear();
            command.CommandText = """
                UPDATE user_commands SET state='interrupted'
                WHERE action IN ('adapter.install','sync.refresh','diagnostics.collect','sync.pin','sync.free-space')
                  AND state IN ('accepted','running','committing');
                """;
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public string DiagnosticDestination(Guid id) =>
        Path.Combine(_diagnosticsDirectory, $"mirrorpulse-{id:N}.zip");

    public async Task PrepareDiagnosticPublicationAsync(Guid id, string temporary, CancellationToken token)
    {
        await using var file = File.OpenRead(temporary);
        byte[] digest = await SHA256.HashDataAsync(file, token).ConfigureAwait(false);
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT INTO diagnostic_publications(command_id,digest)
                SELECT command_id,$digest FROM user_commands
                WHERE command_id=$id AND action='diagnostics.collect' AND state='running';
                """;
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.Parameters.AddWithValue("$digest", digest);
            if (await command.ExecuteNonQueryAsync(token).ConfigureAwait(false) != 1)
                throw new InvalidDataException("The export no longer owns its operation.");
        }
        finally { _gate.Release(); }
    }

    internal async Task<bool> AdmitBackgroundCommandAsync(Guid id, string action, string digest, CancellationToken token)
    {
        if (id == Guid.Empty || action is not ("adapter.install" or "sync.refresh" or "diagnostics.collect" or "sync.pin" or "sync.free-space") ||
            digest.Length != 64 || !digest.All(char.IsAsciiHexDigit))
            throw new ArgumentException("Invalid background command identity.");
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT INTO user_commands(command_id,action,target_id,state)
                    SELECT $id,$action,$target,'accepted'
                    WHERE NOT EXISTS(SELECT 1 FROM conflict_requests WHERE command_id=$id)
                    ON CONFLICT(command_id) DO NOTHING;
                """;
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.Parameters.AddWithValue("$action", action);
            command.Parameters.AddWithValue("$target", digest);
            if (await command.ExecuteNonQueryAsync(token).ConfigureAwait(false) == 1) return true;
            command.CommandText = """
                SELECT 1 FROM user_commands WHERE command_id=$id AND action=$action AND target_id=$target;
                """;
            if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is null)
                throw new ArgumentException("An operation ID cannot identify two different commands.");
            return false;
        }
        finally { _gate.Release(); }
    }

    internal async Task TransitionBackgroundCommandAsync(Guid id, string expected, string next)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await using var command = _connection.CreateCommand();
            command.CommandText = """
                UPDATE user_commands SET state=$next WHERE command_id=$id AND (state=$expected OR (action='adapter.install' AND state='completed' AND $next='completed'))
                    AND action IN ('adapter.install','sync.refresh','diagnostics.collect','sync.pin','sync.free-space');
                """;
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.Parameters.AddWithValue("$next", next);
            command.Parameters.AddWithValue("$expected", expected);
            if (await command.ExecuteNonQueryAsync().ConfigureAwait(false) != 1)
                throw new InvalidDataException("The original command no longer owns this transition.");
        }
        finally { _gate.Release(); }
    }
}
