using Microsoft.Data.Sqlite;
using MirrorPulse.Core.Configuration;

namespace MirrorPulse.Core.State;

public sealed partial class MirrorPulseProductCatalog
{
    private sealed record CatalogDefinition(string Kind, string Owner, string Sql, string? Shape);
    private static IReadOnlyDictionary<string, CatalogDefinition>? _canonicalDefinitions;

    private static async Task<Dictionary<string, CatalogDefinition>> ReadDefinitionsAsync(SqliteConnection db, CancellationToken token)
    {
        var result = new Dictionary<string, CatalogDefinition>(StringComparer.Ordinal);
        await using var command = db.CreateCommand();
        command.CommandText = """
            SELECT name, type, tbl_name, sql,
                CASE type
                    WHEN 'table' THEN json_array(
                        (SELECT json_group_array(json_array(c.name,c.type,c."notnull",c.dflt_value,c.pk,c.hidden) ORDER BY c.name)
                            FROM pragma_table_xinfo(s.name) c),
                        (SELECT json_group_array(json_array(f.id,f.seq,f."table",f."from",f."to",f.on_update,f.on_delete,f.match) ORDER BY f.id,f.seq)
                            FROM pragma_foreign_key_list(s.name) f))
                    WHEN 'index' THEN
                        (SELECT json_group_array(json_array(i.name,i.desc,i.coll,i.key) ORDER BY i.seqno)
                            FROM pragma_index_xinfo(s.name) i)
                END
            FROM sqlite_schema s
            WHERE name NOT GLOB 'sqlite_*' ORDER BY name;
            """;
        await using var rows = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        while (await rows.ReadAsync(token).ConfigureAwait(false))
        {
            if (rows.IsDBNull(3) || !result.TryAdd(rows.GetString(0), new(rows.GetString(1), rows.GetString(2), rows.GetString(3), rows.IsDBNull(4) ? null : rows.GetString(4))))
                throw new InvalidDataException("The product schema has ambiguous object definitions.");
        }
        return result;
    }

    private static async Task<IReadOnlyDictionary<string, CatalogDefinition>> GetReferenceSchemaAsync(
        MirrorPulseStoragePaths paths, MirrorPulseEdition edition, CancellationToken token)
    {
        if (Volatile.Read(ref _canonicalDefinitions) is { } cached) return cached;
        // Derive the reference from a clean product bootstrap, never from the user's catalog.
        string reference = paths.ProductCatalogDatabasePath + ".reference-" + Guid.NewGuid().ToString("N");
        try
        {
            await using var fresh = await OpenCoreAsync(paths, edition, reference, token).ConfigureAwait(false);
            var definitions = await ReadDefinitionsAsync(fresh._connection, token).ConfigureAwait(false);
            return Interlocked.CompareExchange(ref _canonicalDefinitions, definitions, null) ?? definitions;
        }
        finally
        {
            File.Delete(reference);
        }
    }

    // An old trigger can run during a backfill and disappear on a later table
    // rebuild. Validate executable schema before the first migration write.
    private static async Task CheckLegacyTriggersAsync(SqliteConnection db, MirrorPulseStoragePaths paths,
        MirrorPulseEdition edition, CancellationToken token)
    {
        var expected = await GetReferenceSchemaAsync(paths, edition, token).ConfigureAwait(false);
        await using var query = db.CreateCommand();
        query.CommandText = "SELECT name,tbl_name,sql FROM sqlite_schema WHERE type='trigger';";
        await using var rows = await query.ExecuteReaderAsync(token).ConfigureAwait(false);
        while (await rows.ReadAsync(token).ConfigureAwait(false))
        {
            string name = rows.GetString(0);
            if (!expected.TryGetValue(name, out var known) || known.Kind != "trigger" ||
                known.Owner != rows.GetString(1) || !SameCatalogDefinition(name, known.Sql, rows.GetString(2)))
                throw new InvalidDataException("Unrecognized trigger in the historical product catalog.");
        }
    }

    private static async Task<IReadOnlyList<string>> InspectCurrentSchemaAsync(SqliteConnection db,
        MirrorPulseStoragePaths paths, MirrorPulseEdition edition, CancellationToken token)
    {
        var expected = await GetReferenceSchemaAsync(paths, edition, token).ConfigureAwait(false);
        var actual = await ReadDefinitionsAsync(db, token).ConfigureAwait(false);
        var missing = new List<string>();
        bool legacyPositions = !actual.ContainsKey("namespace_member_positions");
        foreach (var (name, definition) in expected)
        {
            if (!actual.Remove(name, out var found))
            {
                // Never recreate history or ownership indexes. These read projections
                // and previously lazy tables can be absent in a supported installation.
                if (name is not ("ix_remote_conflicts_page" or "ix_upload_conflicts_page" or
                    "namespace_transfer_pending_source_root" or "namespace_transfer_pending_target_root" or
                    "root_label_journal_pending_payload_root" or "blocked_local_order" or
                    "pending_installation_cleanup" or "edition_adapter_receipts") &&
                    !(legacyPositions && definition.Owner == "namespace_member_positions"))
                    throw new InvalidDataException($"Missing required catalog object: {name}.");
                if (definition.Kind == "table") missing.Insert(0, definition.Sql);
                else missing.Add(definition.Sql);
            }
            else if (definition.Kind != found.Kind || definition.Owner != found.Owner || definition.Shape != found.Shape ||
                definition.Sql != found.Sql && !SameCatalogDefinition(name, definition.Sql, found.Sql))
            {
                throw new InvalidDataException($"Unrecognized catalog definition: {name}.");
            }
        }
        if (actual.Count != 0) throw new InvalidDataException("The catalog contains unrecognized schema objects.");
        return missing;
    }

    private static bool SameCatalogDefinition(string name, string expected, string actual)
    {
        string left = NormalizeRetiredTransferIndexSql(expected);
        string right = NormalizeRetiredTransferIndexSql(actual);
        if (left == right) return true;
        // SQLite quotes the destination table name after ALTER TABLE RENAME.
        string quoted = $"CREATE TABLE \"{name}\"";
        string plain = $"CREATE TABLE {name}";
        if (left.StartsWith(quoted, StringComparison.Ordinal)) left = plain + left[quoted.Length..];
        if (right.StartsWith(quoted, StringComparison.Ordinal)) right = plain + right[quoted.Length..];
        if (left == right) return true;
        // Schema 13 gained stable_fingerprint via ADD COLUMN, after next_attempt_utc.
        return name == "worker_requests" && right == left.Replace(
            "stable_fingerprint BLOB NULL,attempt INTEGER NOT NULL DEFAULT 0,next_attempt_utc TEXT NULL",
            "attempt INTEGER NOT NULL DEFAULT 0,next_attempt_utc TEXT NULL,stable_fingerprint BLOB NULL", StringComparison.Ordinal);
    }

    private static async Task RequireCurrentSchemaAsync(SqliteConnection db, MirrorPulseStoragePaths paths,
        MirrorPulseEdition edition, CancellationToken token)
    {
        if ((await InspectCurrentSchemaAsync(db, paths, edition, token).ConfigureAwait(false)).Count != 0)
            throw new InvalidDataException("The migrated catalog is missing required indexes.");
    }

    private static async Task RestoreDerivedObjectsAsync(SqliteConnection db, IReadOnlyList<string> repairs, CancellationToken token)
    {
        if (repairs.Count == 0) return;
        using var transaction = db.BeginTransaction();
        await using var command = db.CreateCommand();
        command.Transaction = transaction;
        foreach (string sql in repairs)
        {
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }
        transaction.Commit();
    }
}
