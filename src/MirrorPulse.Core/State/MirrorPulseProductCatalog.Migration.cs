using Microsoft.Data.Sqlite;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Diagnostics;

namespace MirrorPulse.Core.State;

public sealed partial class MirrorPulseProductCatalog
{
    private static async Task<long> ReadCatalogPragmaAsync(SqliteConnection connection, string sql, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync(token).ConfigureAwait(false) is long value
            ? value : throw new InvalidDataException("The product catalog version could not be read.");
    }

    // The original owner lease is held throughout. SQLite backup includes committed WAL
    // pages. Each historical migrator commits only to the private working database.
    internal static async Task UpgradeSnapshotAsync(SqliteConnection source, MirrorPulseStoragePaths paths,
        MirrorPulseEdition edition, long originalVersion, IReadOnlyList<string> repairs, CancellationToken token,
        MirrorPulseCatalogOpenObservation observation = default)
    {
        string prefix = paths.ProductCatalogDatabasePath + ".upgrade-" + Guid.NewGuid().ToString("N");
        string working = prefix + ".working";
        string backup = prefix + ".backup";
        long generation = await ReadCatalogPragmaAsync(source, "PRAGMA data_version;", token).ConfigureAwait(false);
        bool publishing = false;
        bool createdBackup = false;
        bool createdWorking = false;
        try
        {
            await using (var snapshot = await CopyNewDatabaseAsync(source, backup, () => createdBackup = true, token).ConfigureAwait(false))
            {
                await SealSnapshotAsync(snapshot, originalVersion, token).ConfigureAwait(false);
            }

            // Prove that restoration does not depend on the live connection.
            await using (var retained = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = backup,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString()))
            {
                await retained.OpenAsync(token).ConfigureAwait(false);
                await using var copy = await CopyNewDatabaseAsync(retained, working, () => createdWorking = true, token).ConfigureAwait(false);
                await CheckSnapshotAsync(copy, originalVersion, token).ConfigureAwait(false);
                if (originalVersion < CurrentSchemaVersion)
                    await CheckLegacySourcesAsync(copy, paths, edition, token).ConfigureAwait(false);
                await RestoreDerivedObjectsAsync(copy, repairs, token).ConfigureAwait(false);
            }

            await using var candidate = await OpenCoreAsync(paths, edition, working, token).ConfigureAwait(false);
            await CheckSnapshotAsync(candidate._connection, CurrentSchemaVersion, token).ConfigureAwait(false);
            await RequireCurrentSchemaAsync(candidate._connection, paths, edition, token).ConfigureAwait(false);
            observation.Mark(MirrorPulseCatalogOpenPhase.CandidateVerified);
            if (generation != await ReadCatalogPragmaAsync(source, "PRAGMA data_version;", token).ConfigureAwait(false))
                throw new IOException("The product catalog changed during migration.");
            token.ThrowIfCancellationRequested();
            // From here on retain the verified original even if publication or readback fails.
            publishing = true;
            candidate._connection.BackupDatabase(source);
            await CheckSnapshotAsync(source, CurrentSchemaVersion, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            if (createdWorking) File.Delete(working);
            if (createdBackup && !publishing) File.Delete(backup);
        }
    }

    private static async Task SealSnapshotAsync(SqliteConnection snapshot, long version, CancellationToken token)
    {
        // A read-only reopen of a WAL database can leave sidecars next to
        // the retained backup. Keep the recovery image self-contained.
        await using var journal = snapshot.CreateCommand();
        journal.CommandText = "PRAGMA journal_mode=DELETE;";
        if (await journal.ExecuteScalarAsync(token).ConfigureAwait(false) is not "delete")
            throw new IOException("The catalog backup could not be sealed.");
        await CheckSnapshotAsync(snapshot, version, token).ConfigureAwait(false);
    }

    private static async Task<SqliteConnection> CopyNewDatabaseAsync(SqliteConnection source, string target, Action created, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using (new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { created(); }
        var destination = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = target,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        }.ToString());
        try
        {
            await destination.OpenAsync(token).ConfigureAwait(false);
            source.BackupDatabase(destination);
            return destination;
        }
        catch
        {
            await destination.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task CheckSnapshotAsync(SqliteConnection db, long version, CancellationToken token)
    {
        if (await ReadCatalogPragmaAsync(db, "PRAGMA user_version;", token).ConfigureAwait(false) != version)
            throw new InvalidDataException("The catalog snapshot version changed.");
        await using var command = db.CreateCommand();
        command.CommandText = "PRAGMA integrity_check;";
        if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is not "ok")
            throw new InvalidDataException("The catalog snapshot failed integrity verification.");
        command.CommandText = "PRAGMA foreign_key_check;";
        if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is not null)
            throw new InvalidDataException("The catalog snapshot has unresolved foreign keys.");
    }
}
