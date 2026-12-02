using System.Text.Json;
using CfSharp;
using Microsoft.Data.Sqlite;
using MirrorPulse.CloudFiles.CfSharp;
using MirrorPulse.Core.Configuration;

namespace MirrorPulse.CfSharp.CrashProbe;

public static partial class CliFixtureProbe
{
    /// <summary>Interrupts admission of the second synthetic birth and audits the actual committed SQLite prefix.</summary>
    public static async Task<int> RunTransferPollPrefixAsync(string directory, string stage, string? batchId)
    {
        if (Environment.GetEnvironmentVariable("MIRRORPULSE_NATIVE_TEST") != "1")
            throw new InvalidOperationException("Polling interruption requires the disposable native fixture.");
        if (stage == "wait" && batchId is null)
        {
            var batch = await WaitForTransferPollPrefixAsync(directory);
            Console.WriteLine(JsonSerializer.Serialize(new { batchId = batch }, JsonOptions));
            return 0;
        }

        await using var fixture = await OpenTransferFixtureAsync(directory, _ => { });
        if (!fixture.Marker.PollPrefixInterruption || fixture.Marker.SchemaVersion is not (2 or 3))
            throw new InvalidDataException("The stopped fixture did not opt into this polling interruption.");
        var left = fixture.Inventory.Roots[0];
        var right = fixture.Inventory.Roots[1];
        string prefix = $"{left.InstanceId}/poll-root/{left.RootId}/";
        if (stage == "prepare" && batchId is null)
        {
            // This trigger lives exclusively in the private fixture catalog, and faults only
            // admission of the second birth of a two-entry poll on its authenticated left root.
            await ExecutePollFixtureSqlAsync(fixture.Paths, $"""
                CREATE TRIGGER mp_fixture_second_poll_birth BEFORE INSERT ON namespace_remote_birth_entries
                WHEN NEW.instance_id='{left.InstanceId}' AND NEW.batch_id GLOB '{prefix}*'
                     AND NEW.entry_count=2 AND NEW.ordinal=1
                BEGIN SELECT RAISE(ABORT,'mp-fixture-poll-prefix'); END;
                """);
            return 0;
        }

        bool interrupted = stage == "cut";
        if ((!interrupted && stage != "replayed") || batchId is null || !batchId.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidDataException("The audit requires the original scoped batch identity.");
        string[] cursorIds = batchId[prefix.Length..].Split('/');
        if (cursorIds.Length != 2 || cursorIds.Any(value => value.Length != 64 || !value.All(char.IsAsciiHexDigit)))
            throw new InvalidDataException("The original polling batch does not name its two exact cursors.");
        byte[] expectedCursor = Convert.FromHexString(cursorIds[interrupted ? 0 : 1]);

        var pendingStore = new MirrorPulseCatalogRemotePollPendingStore(fixture.Catalog);
        var pending = await pendingStore.LoadAsync(left, default);
        if (interrupted)
        {
            if (pending is null || pending.BatchId != batchId || pending.Previous.Count != 1 ||
                pending.Previous.Values.Single().RelativePath != "forward.bin" ||
                !pending.Candidate.Values.Select(value => value.RelativePath).ToHashSet(StringComparer.Ordinal)
                    .SetEquals(CliTransferFixtureLayout.PollPrefixFiles.Append("forward.bin")))
                throw new InvalidDataException("The cut did not retain exactly the two original discoveries.");
        }
        else if (pending is not null)
            throw new InvalidDataException("The completed prefix still owns a pending polling intent.");

        await using var store = await MirrorPulseCfSharpStateStoreFactory.Create(fixture.Paths).OpenAsync(new(fixture.Paths.SyncRootPath));
        await using var read = await store.BeginTransactionAsync();
        var progress = await read.RemoteBatches.GetAsync(batchId);
        int expectedCount = interrupted ? 1 : 2;
        var expectedStatus = interrupted ? CloudRemoteBatchStatus.Applying : CloudRemoteBatchStatus.Applied;
        if (progress is not { TotalEntryCount: 2 } || progress.Status != expectedStatus ||
            progress.AppliedEntryCount != expectedCount || !progress.Cursor.Span.SequenceEqual(expectedCursor) ||
            pending is not null && !progress.Fingerprint.Span.SequenceEqual(pending.Fingerprint))
            throw new InvalidDataException("The official journal did not retain the requested committed prefix.");
        string fingerprint = Convert.ToHexString(progress.Fingerprint.Span);
        var snapshots = new MirrorPulseFileRemotePollSnapshotStore(fixture.Paths.DataRootPath);
        var leftBaseline = await snapshots.LoadBaselineAsync(left);
        var leftCheckpoint = await read.Checkpoints.GetAsync(MirrorPulseRemoteBatchCoordinator.GetCheckpointName(left.InstanceId, left.RootId));
        var rightBaseline = await snapshots.LoadBaselineAsync(right);
        var rightCheckpoint = await read.Checkpoints.GetAsync(MirrorPulseRemoteBatchCoordinator.GetCheckpointName(right.InstanceId, right.RootId));
        if (leftBaseline is null || leftCheckpoint is null || leftBaseline.Entries.Count != (interrupted ? 1 : 3) ||
            !leftBaseline.Cursor.Span.SequenceEqual(expectedCursor) || !leftCheckpoint.Value.Span.SequenceEqual(expectedCursor) ||
            rightBaseline is null || rightCheckpoint is null || !rightBaseline.Cursor.Span.SequenceEqual(rightCheckpoint.Value.Span))
            throw new InvalidDataException("The committed cursor and snapshots disagree with the expected cut.");

        var members = new List<object>();
        for (int ordinal = 0; ordinal < 2; ordinal++)
        {
            var birth = await fixture.Catalog.ReadNamespaceRemoteBirthAsync(left.InstanceId, batchId, ordinal);
            if (ordinal >= expectedCount)
            {
                if (birth is not null) throw new InvalidDataException("The cut allowed a second birth admission.");
                continue;
            }
            if (birth?.RemoteEntry is not { } entry || birth.RootId != left.RootId || entry.BatchFingerprint != fingerprint ||
                !CliTransferFixtureLayout.PollPrefixFiles.Contains(Path.GetFileName(birth.RelativePath), StringComparer.Ordinal) ||
                ordinal == expectedCount - 1 && entry.ChangeId != progress.LastAppliedChangeId)
                throw new InvalidDataException("The exact birth admission did not survive the interrupted batch.");
            var member = await fixture.Catalog.ReadNamespaceMemberAsync(birth.OperationId);
            var sdkItem = await read.Items.GetByItemIdAsync(entry.ItemId);
            if (member is null || sdkItem is null || sdkItem.IsTombstone || sdkItem.RemoteRevision != entry.RemoteRevision ||
                sdkItem.RelativePath.Replace('\\', '/') != birth.RelativePath.Replace('\\', '/'))
                throw new InvalidDataException("A committed entry lost its original protected member or official item.");
            members.Add(new { ordinal, member.MemberId, entry.ItemId, entry.ChangeId, name = Path.GetFileName(birth.RelativePath) });
        }
        await read.RollbackAsync();
        if (interrupted) await ExecutePollFixtureSqlAsync(fixture.Paths, "DROP TRIGGER mp_fixture_second_poll_birth;");
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            batchId,
            fingerprint,
            applied = expectedCount,
            leftCursor = Convert.ToBase64String(expectedCursor),
            rightCursor = Convert.ToBase64String(rightCheckpoint.Value.Span),
            members
        }, JsonOptions));
        return 0;
    }

    private static async Task<string> WaitForTransferPollPrefixAsync(string directory)
    {
        var (_, paths, marker) = await ReadTransferFixtureInputsAsync(directory);
        if (!marker.PollPrefixInterruption || marker.SchemaVersion is not (2 or 3) ||
            marker.Routes is not { Count: 2 } || marker.Routes.SingleOrDefault(route => route.FixtureSide == "left") is not { } left ||
            !Guid.TryParseExact(left.InstanceId, "D", out Guid instanceId) || !Guid.TryParseExact(left.RootId, "D", out Guid rootId))
            throw new InvalidDataException("Only the exact local fixture route can be observed.");
        await using var connection = OpenPollFixtureDatabase(paths, SqliteOpenMode.ReadOnly);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        await connection.OpenAsync(deadline.Token);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT p.batch_id FROM root_pending_remote_batches p
            JOIN namespace_remote_birth_entries b ON b.instance_id=p.instance_id AND b.batch_id=p.batch_id
            JOIN namespace_members m ON m.birth_operation_id=b.operation_id
            WHERE p.instance_id=$instance AND p.root_id=$root AND b.entry_count=2 AND b.ordinal=0;
            """;
        command.Parameters.AddWithValue("$instance", instanceId.ToString("D"));
        command.Parameters.AddWithValue("$root", rootId.ToString("D"));
        while (true)
        {
            if (await command.ExecuteScalarAsync(deadline.Token) is string batch) return batch;
            await Task.Delay(150, deadline.Token);
        }
    }

    private static async Task ExecutePollFixtureSqlAsync(MirrorPulseStoragePaths paths, string statement)
    {
        await using var connection = OpenPollFixtureDatabase(paths, SqliteOpenMode.ReadWrite);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = statement;
        await command.ExecuteNonQueryAsync();
    }

    private static SqliteConnection OpenPollFixtureDatabase(MirrorPulseStoragePaths paths, SqliteOpenMode mode) =>
        new(new SqliteConnectionStringBuilder { DataSource = paths.ProductCatalogDatabasePath, Mode = mode, Pooling = false }.ToString());
}
