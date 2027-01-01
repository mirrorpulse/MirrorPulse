using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Diagnostics;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.State;

namespace MirrorPulse.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class MirrorPulseCatalogFreshSchemaTests
{
    [TestMethod]
    [DataRow("original_directory_retirements", 105)]
    [DataRow("original_directory_plans", 106)]
    [DataRow("original_atomic_directory_batches", 107)]
    [DataRow("original_atomic_directory_journal", 108)]
    [DataRow("journal_directory_moves", 109)]
    [DataRow("namespace_directory_transfer_admissions", 111)]
    [DataRow("namespace_directory_transfer_target_births", 112)]
    [DataRow("namespace_directory_transfer_source_deletions", 113)]
    [DataRow("namespace_directory_transfer_retirements", 114)]
    [DataRow("namespace_directory_transfer_acknowledgements", 115)]
    [DataRow("namespace_directory_transfer_durable_copies", 117)]
    [DataRow("namespace_directory_transfer_copy_preparations", 118)]
    [DataRow("namespace_directory_transfer_start_recoveries", 120)]
    public async Task DirectoryHistoryIsCreatedOnlyBeforeItsIntroduction(string table, int introduced)
    {
        using var fixture = new Fixture();
        var paths = fixture.Paths("transfer");
        var id = Guid.NewGuid();
        await using (var catalog = await MirrorPulseProductCatalog.OpenForHostAsync(paths))
            await catalog.SaveUserCommandAsync(new(id, "status", "original", "pending"));
        var expected = await ReadSchemaAsync(paths);
        await RemoveTableAsync(introduced - 1);
        await using (var migrated = await MirrorPulseProductCatalog.OpenForHostAsync(paths))
            Assert.AreEqual("original", (await migrated.ReadUserCommandAsync(id))!.TargetId);
        var actual = await ReadSchemaAsync(paths);
        CollectionAssert.AreEqual(expected.Definitions, actual.Definitions);
        Assert.AreEqual(0L, actual.Rows[table]);
        Assert.AreEqual(expected.Version, actual.Version);
        await RemoveTableAsync(introduced);
        var before = await File.ReadAllBytesAsync(paths.ProductCatalogDatabasePath);
        var failure = await Assert.ThrowsExactlyAsync<CatalogRecoveryException>(async () =>
        {
            await using var unexpected = await MirrorPulseProductCatalog.OpenForHostAsync(paths);
        });
        Assert.AreEqual(CatalogRecoveryKind.CatalogRecoveryRequired, failure.Kind);
        CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(paths.ProductCatalogDatabasePath));

        async Task RemoveTableAsync(int version)
        {
            await using var writer = Connection(paths);
            await writer.OpenAsync();
            await using var query = writer.CreateCommand();
            query.CommandText = $"PRAGMA journal_mode=DELETE; DROP TABLE {table}; PRAGMA user_version={version};";
            await query.ExecuteNonQueryAsync();
        }
    }

    [TestMethod]
    [DataRow("PRAGMA user_version=9999;", "CatalogVersionUnsupported")]
    [DataRow("ALTER TABLE user_commands ADD COLUMN private_user_field TEXT;", "CatalogRecoveryRequired")]
    [DataRow("CREATE TRIGGER private_user_trigger AFTER INSERT ON user_commands BEGIN SELECT 1; END;", "CatalogRecoveryRequired")]
    [DataRow("PRAGMA user_version=124; CREATE TRIGGER private_user_trigger AFTER INSERT ON operation_events BEGIN SELECT 1; END;", "CatalogRecoveryRequired")]
    [DataRow("DROP INDEX ix_conflict_requests_owner;", "CatalogRecoveryRequired")]
    public async Task HostRefusesUnknownDefinitionsBeforeApplyingRepairs(string change, string code)
    {
        using var fixture = new Fixture();
        var paths = fixture.Paths("unknown");
        await using (var first = await MirrorPulseProductCatalog.OpenForHostAsync(paths)) { }
        await using (var writer = Connection(paths))
        {
            await writer.OpenAsync();
            await using var query = writer.CreateCommand();
            query.CommandText = "PRAGMA journal_mode=DELETE; DROP INDEX ix_remote_conflicts_page; " + change;
            await query.ExecuteNonQueryAsync();
        }
        byte[] before = await File.ReadAllBytesAsync(paths.ProductCatalogDatabasePath);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var error = await Assert.ThrowsExactlyAsync<CatalogRecoveryException>(() => MirrorPulseProductCatalog.OpenForHostAsync(paths));
            Assert.AreEqual(code, error.Code);
            Assert.IsFalse(error.Message.Contains("private_user", StringComparison.Ordinal));
            CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(paths.ProductCatalogDatabasePath));
        }
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    public async Task CurrentCatalogAcceptsPartialIndexFormattingButRejectsDifferentPredicates(int value)
    {
        using var fixture = new Fixture();
        var paths = fixture.Paths("predicate");
        await using (var first = await MirrorPulseProductCatalog.OpenForHostAsync(paths)) { }
        await using (var writer = Connection(paths))
        {
            await writer.OpenAsync();
            await using var command = writer.CreateCommand();
            command.CommandText = "DROP INDEX root_label_journal_pending_status; " +
                "CREATE INDEX root_label_journal_pending_status ON root_label_journal_acknowledgements (operation_id, root_id) " +
                $"WHERE status = {value};";
            await command.ExecuteNonQueryAsync();
        }
        var prior = await ReadSchemaAsync(paths);
        if (value == 0)
        {
            await using var reopened = await MirrorPulseProductCatalog.OpenForHostAsync(paths);
        }
        else
        {
            var rejected = await Assert.ThrowsExactlyAsync<CatalogRecoveryException>(() => MirrorPulseProductCatalog.OpenForHostAsync(paths));
            Assert.AreEqual(CatalogRecoveryKind.CatalogRecoveryRequired, rejected.Kind);
        }
        CollectionAssert.AreEqual(prior.Definitions, (await ReadSchemaAsync(paths)).Definitions);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task UploadProofLookupIsIndexedAfterUpgradeOrProjectionRepair(bool upgrade)
    {
        using var fixture = new Fixture();
        var paths = fixture.Paths("proof-index");
        await using (var first = await MirrorPulseProductCatalog.OpenForHostAsync(paths)) { }
        var expected = await ReadSchemaAsync(paths);
        await using (var writer = Connection(paths))
        {
            await writer.OpenAsync();
            await using var query = writer.CreateCommand();
            query.CommandText = "DROP INDEX ix_content_acceptance_item;" + (upgrade ? " PRAGMA user_version=126;" : "");
            await query.ExecuteNonQueryAsync();
        }
        await using var reopened = await MirrorPulseProductCatalog.OpenForHostAsync(paths);
        CollectionAssert.AreEqual(expected.Definitions, (await ReadSchemaAsync(paths)).Definitions);
        await using var reader = Connection(paths);
        await reader.OpenAsync();
        await using var plan = reader.CreateCommand();
        plan.CommandText = """
            EXPLAIN QUERY PLAN SELECT operation_id FROM content_acceptance_proofs
            WHERE json_extract(CAST(payload AS TEXT),'$.AcceptedItemId')=$item;
            """;
        plan.Parameters.AddWithValue("$item", Guid.NewGuid().ToString("D"));
        await using var rows = await plan.ExecuteReaderAsync();
        Assert.IsTrue(await rows.ReadAsync());
        StringAssert.Contains(rows.GetString(3), "ix_content_acceptance_item");
    }

    [TestMethod]
    public async Task HostRepairsOnlyDerivedPageIndexAndRetainsExclusiveOwnership()
    {
        using var fixture = new Fixture();
        var paths = fixture.Paths("repair");
        await using (var first = await MirrorPulseProductCatalog.OpenForHostAsync(paths)) { }
        var expected = await ReadSchemaAsync(paths);
        await using (var writer = Connection(paths))
        {
            await writer.OpenAsync();
            await using var query = writer.CreateCommand();
            query.CommandText = "DROP INDEX ix_upload_conflicts_page;";
            await query.ExecuteNonQueryAsync();
        }
        await using var repaired = await MirrorPulseProductCatalog.OpenForHostAsync(paths);
        CollectionAssert.AreEqual(expected.Definitions, (await ReadSchemaAsync(paths)).Definitions);
        var busy = await Assert.ThrowsExactlyAsync<CatalogRecoveryException>(() => MirrorPulseProductCatalog.OpenForHostAsync(paths));
        Assert.AreEqual("CatalogInUse", busy.Code);
    }

    [TestMethod]
    public async Task HostReportsCorruptDatabaseWithoutResettingItsBytes()
    {
        using var fixture = new Fixture();
        var paths = fixture.Paths("corrupt");
        Directory.CreateDirectory(Path.GetDirectoryName(paths.ProductCatalogDatabasePath)!);
        byte[] bytes = Enumerable.Repeat((byte)97, 4096).ToArray();
        await File.WriteAllBytesAsync(paths.ProductCatalogDatabasePath, bytes);
        var error = await Assert.ThrowsExactlyAsync<CatalogRecoveryException>(() => MirrorPulseProductCatalog.OpenForHostAsync(paths));
        Assert.AreEqual("CatalogCorrupt", error.Code);
        var refused = await Assert.ThrowsExactlyAsync<CatalogRecoveryException>(() => MirrorPulseProductCatalog.BackupForHostAsync(paths));
        Assert.AreEqual(CatalogRecoveryKind.CatalogCorrupt, refused.Kind);
        Assert.IsEmpty(Directory.GetFiles(Path.GetDirectoryName(paths.ProductCatalogDatabasePath)!, "*.backup"));
        CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(paths.ProductCatalogDatabasePath));
    }

    [TestMethod]
    public async Task StartupCanRetryAfterCatalogAccessIsRestored()
    {
        using var fixture = new Fixture();
        var paths = fixture.Paths("denied");
        string owner = paths.ProductCatalogDatabasePath + ".owner";
        Directory.CreateDirectory(owner);
        var error = await Assert.ThrowsExactlyAsync<CatalogRecoveryException>(() => MirrorPulseProductCatalog.OpenForHostAsync(paths));
        Assert.AreEqual(CatalogRecoveryKind.CatalogUnavailable, error.Kind);
        Assert.IsFalse(error.Message.Contains(owner, StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(File.Exists(paths.ProductCatalogDatabasePath));
        Directory.Delete(owner);
        await using var catalog = await MirrorPulseProductCatalog.OpenForHostAsync(paths);
        Assert.IsEmpty((await catalog.ReadAdapterTopologyAsync()).Instances);
    }

    [TestMethod]
    public async Task StorageFailuresPreserveCauseWithoutExposingPaths()
    {
        foreach (Exception cause in new Exception[]
        {
            new SqliteException("private-path", 13), new IOException("private-path", unchecked((int)0x80070070)),
            new IOException("private-path", unchecked((int)0x80070027)), new SqliteException("private-path", 3),
            new SqliteException("private-path", 8), new SqliteException("private-path", 14)
        })
        {
            var error = await Assert.ThrowsExactlyAsync<CatalogRecoveryException>(() =>
                MirrorPulseProductCatalog.WithRecoveryGuidanceAsync(() => Task.FromException<int>(cause)));
            Assert.AreSame(cause, error.InnerException);
            Assert.IsFalse(error.Message.Contains("private-path", StringComparison.Ordinal));
            Assert.AreEqual(cause is SqliteException { SqliteErrorCode: not 13 }
                ? CatalogRecoveryKind.CatalogUnavailable : CatalogRecoveryKind.CatalogStorageFull, error.Kind);
        }
    }

    [TestMethod]
    public async Task OfflineBackupIncludesCommittedWalWithoutMigratingAnUnknownSchema()
    {
        using var fixture = new Fixture();
        var paths = fixture.Paths("manual");
        var directory = Path.GetDirectoryName(paths.ProductCatalogDatabasePath)!;
        await using (var active = await MirrorPulseProductCatalog.OpenAsync(paths))
        {
            var blocked = await Assert.ThrowsExactlyAsync<CatalogRecoveryException>(() => MirrorPulseProductCatalog.BackupForHostAsync(paths));
            Assert.AreEqual(CatalogRecoveryKind.CatalogInUse, blocked.Kind);
            Assert.IsEmpty(Directory.GetFiles(directory, "*.backup"));
        }
        await using var writer = Connection(paths);
        await writer.OpenAsync();
        await using var command = writer.CreateCommand();
        command.CommandText = """
            PRAGMA wal_autocheckpoint=0;
            CREATE TABLE future_data(value TEXT NOT NULL);
            INSERT INTO future_data VALUES('retained');
            PRAGMA user_version=50000;
            """;
        await command.ExecuteNonQueryAsync();
        Assert.IsTrue(File.Exists(paths.ProductCatalogDatabasePath + "-wal"));
        string backup = await MirrorPulseProductCatalog.BackupForHostAsync(paths);
        Assert.AreNotEqual(backup, await MirrorPulseProductCatalog.BackupForHostAsync(paths));
        Assert.IsEmpty(Directory.GetFiles(directory, "*.working"));
        await using var restored = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = backup, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        await restored.OpenAsync();
        await using var read = restored.CreateCommand();
        read.CommandText = "SELECT value FROM future_data;";
        Assert.AreEqual("retained", await read.ExecuteScalarAsync());
        read.CommandText = command.CommandText = "PRAGMA user_version;";
        Assert.AreEqual(50000L, await read.ExecuteScalarAsync());
        Assert.AreEqual(50000L, await command.ExecuteScalarAsync());
    }

    [TestMethod]
    public async Task EarlierVersionRetainsCommittedWalAndRestoresWithoutReplayingTheUpgrade()
    {
        using var fixture = new Fixture();
        var paths = fixture.Paths("wal");
        var id = Guid.NewGuid();
        await using (var first = await MirrorPulseProductCatalog.OpenAsync(paths))
            await first.SaveUserCommandAsync(new(id, "status", "original", "pending"));
        await using var writer = Connection(paths);
        await writer.OpenAsync();
        await using var query = writer.CreateCommand();
        query.CommandText = "PRAGMA wal_autocheckpoint=0; DROP TABLE diagnostic_publications; PRAGMA user_version=124;";
        await query.ExecuteNonQueryAsync();
        Assert.IsTrue(File.Exists(paths.ProductCatalogDatabasePath + "-wal"));
        await using (var upgraded = await MirrorPulseProductCatalog.OpenAsync(paths))
            Assert.AreEqual("original", (await upgraded.ReadUserCommandAsync(id))!.TargetId);
        await using (var reopened = await MirrorPulseProductCatalog.OpenAsync(paths))
            Assert.AreEqual("pending", (await reopened.ReadUserCommandAsync(id))!.State);
        string directory = Path.GetDirectoryName(paths.ProductCatalogDatabasePath)!;
        string saved = Directory.GetFiles(directory, "product.db.upgrade-*.backup").Single();
        Assert.IsEmpty(Directory.GetFiles(directory, "*.working"));
        await using var backup = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = saved,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        await backup.OpenAsync();
        await using var restored = new SqliteConnection("Data Source=:memory:");
        await restored.OpenAsync();
        backup.BackupDatabase(restored);
        await using var read = restored.CreateCommand();
        read.CommandText = "PRAGMA user_version;";
        Assert.AreEqual(124L, await read.ExecuteScalarAsync());
        read.CommandText = "SELECT count(*) FROM sqlite_master WHERE name='diagnostic_publications';";
        Assert.AreEqual(0L, await read.ExecuteScalarAsync());
        read.CommandText = "SELECT count(*) FROM user_commands;";
        Assert.AreEqual(1L, await read.ExecuteScalarAsync());
    }

    [TestMethod]
    public async Task Version125UpgradePreservesDefinitionsAndExistingHistory()
    {
        using var fixture = new Fixture();
        var paths = fixture.Paths("release-history");
        var id = Guid.NewGuid();
        await using (var catalog = await MirrorPulseProductCatalog.OpenForHostAsync(paths))
            await catalog.SaveUserCommandAsync(new(id, "status", "original", "pending"));
        var expected = await ReadSchemaAsync(paths);
        await using (var writer = Connection(paths))
        {
            await writer.OpenAsync();
            await using var command = writer.CreateCommand();
            command.CommandText = "PRAGMA user_version=125;";
            await command.ExecuteNonQueryAsync();
        }
        await using (var migrated = await MirrorPulseProductCatalog.OpenForHostAsync(paths))
            Assert.AreEqual("original", (await migrated.ReadUserCommandAsync(id))!.TargetId);

        var actual = await ReadSchemaAsync(paths);
        Assert.IsTrue(actual.Version > 125);
        CollectionAssert.AreEqual(expected.Definitions, actual.Definitions);
        string directory = Path.GetDirectoryName(paths.ProductCatalogDatabasePath)!;
        string backup = Directory.GetFiles(directory, "product.db.upgrade-*.backup").Single();
        await using var prior = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = backup,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        await prior.OpenAsync();
        await using var read = prior.CreateCommand();
        read.CommandText = "PRAGMA user_version;";
        Assert.AreEqual(125L, await read.ExecuteScalarAsync());
        read.CommandText = "SELECT count(*) FROM user_commands;";
        Assert.AreEqual(1L, await read.ExecuteScalarAsync());
    }

    [TestMethod]
    public async Task PublicationOutOfSpaceKeepsOriginalAndRestorableSnapshot()
    {
        using var fixture = new Fixture();
        var paths = fixture.Paths("full");
        var id = Guid.NewGuid();
        await using (var first = await MirrorPulseProductCatalog.OpenAsync(paths))
            await first.SaveUserCommandAsync(new(id, "status", "original", "pending"));
        await using (var source = Connection(paths))
        {
            await source.OpenAsync();
            await using var query = source.CreateCommand();
            query.CommandText = "DROP TABLE diagnostic_publications; PRAGMA user_version=124; VACUUM; PRAGMA max_page_count=1;";
            await query.ExecuteNonQueryAsync();
            var full = await Assert.ThrowsAsync<SqliteException>(() =>
                MirrorPulseProductCatalog.UpgradeSnapshotAsync(source, paths, ProductInfo.Edition, 124, [], default));
            Assert.AreEqual(13, full.SqliteErrorCode);
            query.CommandText = "PRAGMA user_version;";
            Assert.AreEqual(124L, await query.ExecuteScalarAsync());
            query.CommandText = "PRAGMA integrity_check;";
            Assert.AreEqual("ok", await query.ExecuteScalarAsync());
        }

        var directory = Path.GetDirectoryName(paths.ProductCatalogDatabasePath)!;
        Assert.IsEmpty(Directory.GetFiles(directory, "*.working"));
        string backup = Directory.GetFiles(directory, "*.backup").Single();
        await using (var saved = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = backup, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        {
            await saved.OpenAsync();
            await using var query = saved.CreateCommand();
            query.CommandText = "PRAGMA user_version;";
            Assert.AreEqual(124L, await query.ExecuteScalarAsync());
        }
        await using var retry = await MirrorPulseProductCatalog.OpenForHostAsync(paths);
        Assert.AreEqual("original", (await retry.ReadUserCommandAsync(id))!.TargetId);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task InterruptedCandidateCannotOverwriteLiveCatalog(bool cancel)
    {
        using var fixture = new Fixture();
        var paths = fixture.Paths("interrupted");
        using var stop = new CancellationTokenSource();
        var id = Guid.NewGuid();
        await using (var first = await MirrorPulseProductCatalog.OpenAsync(paths))
            await first.SaveUserCommandAsync(new(id, "status", "original", "pending"));
        await using (var warm = await MirrorPulseProductCatalog.OpenAsync(paths)) { }
        await using var writer = Connection(paths);
        await writer.OpenAsync();
        await using var query = writer.CreateCommand();
        query.CommandText = "DROP TABLE diagnostic_publications; PRAGMA user_version=124;";
        await query.ExecuteNonQueryAsync();
        using var observer = new BeforeSchema(() =>
        {
            if (cancel) stop.Cancel();
            else
            {
                query.CommandText = "UPDATE user_commands SET target_id='changed';";
                Assert.AreEqual(1, query.ExecuteNonQuery());
            }
        }, MirrorPulseCatalogOpenPhase.CandidateVerified);
        if (cancel)
            await Assert.ThrowsAsync<OperationCanceledException>(() => MirrorPulseProductCatalog.OpenForHostAsync(paths, stop.Token));
        else
            await Assert.ThrowsAsync<IOException>(() => MirrorPulseProductCatalog.OpenForHostAsync(paths));
        Assert.IsTrue(observer.Invoked);
        Assert.IsNull(observer.Failure);
        query.CommandText = "PRAGMA user_version;";
        Assert.AreEqual(124L, await query.ExecuteScalarAsync());
        Assert.IsEmpty(Directory.GetFiles(Path.GetDirectoryName(paths.ProductCatalogDatabasePath)!, "*.upgrade-*"));
        await using var retry = await MirrorPulseProductCatalog.OpenForHostAsync(paths);
        Assert.AreEqual(cancel ? "original" : "changed", (await retry.ReadUserCommandAsync(id))!.TargetId);
    }

    [TestMethod]
    public async Task LateSchemaRejectionDoesNotCommitEarlierIndexRepair()
    {
        using var fixture = new Fixture();
        var paths = fixture.Paths("late");
        await using (var first = await MirrorPulseProductCatalog.OpenAsync(paths)) { }
        await using (var writer = Connection(paths))
        {
            await writer.OpenAsync();
            await using var query = writer.CreateCommand();
            query.CommandText = """
                DROP INDEX ix_remote_conflicts_page;
                ALTER TABLE conflict_keep_remote_file_actions ADD COLUMN unknown_field TEXT;
                PRAGMA user_version=124;
                """;
            await query.ExecuteNonQueryAsync();
        }
        var original = await ReadSchemaAsync(paths);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => MirrorPulseProductCatalog.OpenAsync(paths));
        var retained = await ReadSchemaAsync(paths);
        CollectionAssert.AreEqual(original.Definitions, retained.Definitions);
        Assert.AreEqual(original.Version, retained.Version);
    }

    [TestMethod]
    public async Task NewlyCreatedCatalogHasEveryOriginalEmptyFileSchemaDefinitionAndNoPreparedRows()
    {
        using var fixture = new Fixture(); var fresh = fixture.Paths("new"); var existing = fixture.Paths("existing-empty");
        Directory.CreateDirectory(Path.GetDirectoryName(existing.ProductCatalogDatabasePath)!);
        await File.WriteAllBytesAsync(existing.ProductCatalogDatabasePath, []);
        await using (var catalog = await MirrorPulseProductCatalog.OpenAsync(fresh)) { }
        await using (var catalog = await MirrorPulseProductCatalog.OpenAsync(existing)) { }
        var actual = await ReadSchemaAsync(fresh); var original = await ReadSchemaAsync(existing);
        CollectionAssert.AreEqual(original.Definitions, actual.Definitions);
        Assert.AreEqual(original.Version, actual.Version);
        Assert.HasCount(original.Rows.Count, actual.Rows);
        foreach (var table in actual.Rows) { Assert.AreEqual(0L, table.Value); Assert.AreEqual(original.Rows[table.Key], table.Value); }
        Assert.IsFalse(File.Exists(fresh.CfSharpStateDatabasePath)); Assert.IsFalse(Directory.Exists(fresh.SyncRootPath));
    }

    [TestMethod]
    public async Task ExistingCatalogRetainsItsUserCommandInsteadOfReapplyingTheFreshSchema()
    {
        using var fixture = new Fixture(); var paths = fixture.Paths("history"); Guid command = Guid.NewGuid(); string original;
        await using (var catalog = await MirrorPulseProductCatalog.OpenAsync(paths))
        {
            await catalog.SaveUserCommandAsync(new(command, "status", "retained", "pending"));
            original = JsonSerializer.Serialize(await catalog.ReadUserCommandAsync(command));
        }
        await using var reopened = await MirrorPulseProductCatalog.OpenAsync(paths);
        Assert.AreEqual(original, JsonSerializer.Serialize(await reopened.ReadUserCommandAsync(command)));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ANewFileThatAcquiresForeignSchemaOrVersionIsRefusedWithoutChangingIt(bool setVersion)
    {
        using var fixture = new Fixture(); var paths = fixture.Paths("raced");
        using var observer = new BeforeSchema(() =>
        {
            using var connection = Connection(paths); connection.Open(); using var query = connection.CreateCommand();
            query.CommandText = setVersion ? "PRAGMA user_version=1;" : "CREATE TABLE retained_external(payload TEXT NOT NULL); INSERT INTO retained_external VALUES('original');";
            query.ExecuteNonQuery();
        });
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => MirrorPulseProductCatalog.OpenAsync(paths));
        Assert.IsTrue(observer.Invoked); Assert.IsNull(observer.Failure);
        await using var verify = Connection(paths); await verify.OpenAsync(); await using var query = verify.CreateCommand();
        if (setVersion) { query.CommandText = "PRAGMA user_version;"; Assert.AreEqual(1L, await query.ExecuteScalarAsync()); }
        else
        {
            query.CommandText = "SELECT payload FROM retained_external;"; Assert.AreEqual("original", await query.ExecuteScalarAsync());
            query.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE name NOT LIKE 'sqlite_%';"; Assert.AreEqual(1L, await query.ExecuteScalarAsync());
        }
        Assert.IsFalse(File.Exists(paths.ProductCatalogDatabasePath + ".owner"));
    }

    [TestMethod]
    public async Task CancellationBeforeFreshDdlKeepsTheFileWithoutPartialSchemaOrVersion()
    {
        using var fixture = new Fixture(); var paths = fixture.Paths("cancelled"); using var stop = new CancellationTokenSource();
        using var observer = new BeforeSchema(stop.Cancel);
        var failure = await Assert.ThrowsAsync<OperationCanceledException>(() => MirrorPulseProductCatalog.OpenAsync(paths, stop.Token));
        Assert.AreEqual(stop.Token, failure.CancellationToken); Assert.IsTrue(observer.Invoked);
        await using var verify = Connection(paths); await verify.OpenAsync(); await using var query = verify.CreateCommand();
        query.CommandText = "SELECT COUNT(*) FROM sqlite_master;"; Assert.AreEqual(0L, await query.ExecuteScalarAsync());
        query.CommandText = "PRAGMA user_version;"; Assert.AreEqual(0L, await query.ExecuteScalarAsync());
        Assert.IsFalse(File.Exists(paths.ProductCatalogDatabasePath + ".owner"));
    }

    [TestMethod]
    public async Task FreshCatalogKeepsWalFullSynchronizationAndItsCompleteForeignKeyGraph()
    {
        using var fixture = new Fixture(); var paths = fixture.Paths("policies");
        await using var catalog = await MirrorPulseProductCatalog.OpenAsync(paths);
        await using var verify = Connection(paths); await verify.OpenAsync(); await using var query = verify.CreateCommand();
        query.CommandText = "PRAGMA journal_mode;"; Assert.AreEqual("wal", await query.ExecuteScalarAsync());
        query.CommandText = "PRAGMA synchronous;"; Assert.AreEqual(2L, await query.ExecuteScalarAsync());
        query.CommandText = "PRAGMA foreign_key_check;"; await using var rows = await query.ExecuteReaderAsync(); Assert.IsFalse(await rows.ReadAsync());
    }

    private static async Task<(string[] Definitions, Dictionary<string, long> Rows, long Version)> ReadSchemaAsync(MirrorPulseStoragePaths paths)
    {
        await using var connection = Connection(paths); await connection.OpenAsync(); var definitions = new List<string>(); var tables = new List<string>();
        await using (var query = connection.CreateCommand())
        {
            query.CommandText = "SELECT type,name,tbl_name,sql FROM sqlite_master WHERE sql IS NOT NULL AND name NOT LIKE 'sqlite_%' ORDER BY type,name;";
            await using var reader = await query.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                definitions.Add(reader.GetString(0) + "|" + reader.GetString(1) + "|" + reader.GetString(2) + "|" + reader.GetString(3));
                if (reader.GetString(0) == "table") tables.Add(reader.GetString(1));
            }
        }
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (string table in tables)
        {
            if (table.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_')) throw new InvalidDataException("Unexpected product schema name.");
            await using var query = connection.CreateCommand(); query.CommandText = "SELECT COUNT(*) FROM \"" + table + "\";";
            counts.Add(table, (long)(await query.ExecuteScalarAsync())!);
        }
        await using var version = connection.CreateCommand(); version.CommandText = "PRAGMA user_version;";
        return (definitions.ToArray(), counts, (long)(await version.ExecuteScalarAsync())!);
    }

    private static SqliteConnection Connection(MirrorPulseStoragePaths paths) => new(new SqliteConnectionStringBuilder
    { DataSource = paths.ProductCatalogDatabasePath, Pooling = false, ForeignKeys = true }.ToString());

    private sealed class BeforeSchema : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly string _phase; private readonly Action _action; private readonly IDisposable _sources; private readonly List<IDisposable> _events = [];
        internal bool Invoked { get; private set; }
        internal Exception? Failure { get; private set; }
        internal BeforeSchema(Action action, MirrorPulseCatalogOpenPhase phase = MirrorPulseCatalogOpenPhase.BaseSchemaCreating) { _phase = phase.ToString(); _action = action; _sources = DiagnosticListener.AllListeners.Subscribe(this); }
        public void OnNext(DiagnosticListener value)
        { if (value.Name == MirrorPulseCatalogOpenObservation.SourceName) _events.Add(value.Subscribe(this)); }
        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (Invoked || value.Key != _phase) return;
            Invoked = true; try { _action(); } catch (Exception failure) { Failure = failure; }
        }
        public void OnError(Exception error) { }
        public void OnCompleted() { }
        public void Dispose() { _sources.Dispose(); foreach (var subscription in _events) subscription.Dispose(); }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _directory = Path.Combine(Environment.GetEnvironmentVariable("MP_TEST_WORKSPACE") ?? Path.GetTempPath(), "MirrorPulse-catalog-fresh-" + Guid.NewGuid().ToString("N"));
        internal MirrorPulseStoragePaths Paths(string name) => new(Path.Combine(_directory, name, "sync-unused"), Path.Combine(_directory, name, "private"));
        public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true); }
    }
}
