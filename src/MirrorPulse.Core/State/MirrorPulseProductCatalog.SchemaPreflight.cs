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

    // These tables are replaced by INSERT ... SELECT and DROP. Unknown columns
    // and indexes disappear during that step, so check the source before copying.
    private const string LegacyRetirementTable = """
        CREATE TABLE namespace_member_retirements(
            operation_id TEXT NOT NULL PRIMARY KEY,member_id TEXT NOT NULL REFERENCES namespace_members(member_id),
            payload BLOB NOT NULL,fingerprint BLOB NOT NULL CHECK(length(fingerprint)=32),
            phase INTEGER NOT NULL CHECK(phase IN (0,1,2,3)))
        """;

    private static readonly Dictionary<string, string> LegacyRebuildSources = new(StringComparer.Ordinal)
    {
        ["namespace_member_retirements"] = LegacyRetirementTable,
        ["namespace_initialization_roots"] = """
            CREATE TABLE namespace_initialization_roots(
                root_id TEXT PRIMARY KEY, operation_id TEXT NOT NULL REFERENCES namespace_initialization_intents(operation_id),
                manifest_id TEXT NOT NULL UNIQUE)
            """,
        ["namespace_birth_intents"] = """
            CREATE TABLE namespace_birth_intents(
                operation_id TEXT PRIMARY KEY,
                parent_evidence_id TEXT NOT NULL REFERENCES namespace_permission_baselines(evidence_id),
                parent_operation_id TEXT NOT NULL REFERENCES namespace_permission_changes(operation_id),
                relative_path_key TEXT NOT NULL, payload BLOB NOT NULL,
                fingerprint BLOB NOT NULL CHECK(length(fingerprint)=32))
            """,
        ["namespace_birth_reservations"] = """
            CREATE TABLE namespace_birth_reservations(
                parent_evidence_id TEXT NOT NULL REFERENCES namespace_permission_baselines(evidence_id),
                child_name_key TEXT NOT NULL,
                operation_id TEXT NOT NULL UNIQUE REFERENCES namespace_birth_intents(operation_id),
                PRIMARY KEY(parent_evidence_id,child_name_key))
            """,
        ["namespace_birth_protections"] = """
            CREATE TABLE namespace_birth_protections(
                sequence INTEGER PRIMARY KEY AUTOINCREMENT,
                protection_id TEXT NOT NULL UNIQUE,
                birth_operation_id TEXT NOT NULL REFERENCES namespace_birth_observations(operation_id),
                previous_protection_id TEXT NULL UNIQUE REFERENCES namespace_birth_protections(protection_id),
                parent_permission_operation_id TEXT NOT NULL REFERENCES namespace_permission_changes(operation_id),
                payload BLOB NOT NULL, fingerprint BLOB NOT NULL CHECK(length(fingerprint)=32))
            """
    };

    private static async Task CheckLegacySourcesAsync(SqliteConnection db, MirrorPulseStoragePaths paths,
        MirrorPulseEdition edition, CancellationToken token)
    {
        var expected = await GetReferenceSchemaAsync(paths, edition, token).ConfigureAwait(false);
        var legacyBirthTables = 0;
        foreach (var (name, found) in await ReadDefinitionsAsync(db, token).ConfigureAwait(false))
        {
            bool rebuilt = LegacyRebuildSources.ContainsKey(found.Owner) ||
                found.Owner is "remote_identity_generation_history" or "remote_identity_generations";
            // Trigger bodies can run during backfill. The generation migrator already
            // checks both versions of its tables, but not their attached indexes.
            if (found.Kind != "trigger" && !(rebuilt && found.Kind == "index") && !LegacyRebuildSources.ContainsKey(name))
                continue;
            if (expected.TryGetValue(name, out var known) && known.Kind == found.Kind &&
                known.Owner == found.Owner && SameCatalogDefinition(name, known.Sql, found.Sql)) continue;
            if (found.Kind != "table" || !LegacyRebuildSources.TryGetValue(name, out var legacy) ||
                !SameCatalogDefinition(name, legacy, found.Sql))
                throw new InvalidDataException("Unrecognized historical catalog definition before migration.");
            if (name.StartsWith("namespace_birth_", StringComparison.Ordinal)) legacyBirthTables++;
        }
        if (legacyBirthTables is not (0 or 3))
            throw new InvalidDataException("The catalog mixes different generations of birth evidence.");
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
                if (name is not ("ix_remote_conflicts_page" or "ix_upload_conflicts_page" or "ix_content_acceptance_item" or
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
