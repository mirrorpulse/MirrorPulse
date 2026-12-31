using System.Text.Json;
using MirrorPulse.Cli;
using MirrorPulse.Control.Client;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Control.Dispatch;
using MirrorPulse.Control.Transport;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Conflicts;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.Localization;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.Cli.Tests;

// Compile the actual Host query source into this boundary test assembly.
// Requests cross the production current-user pipe; no Cloud Files Host starts.
[TestClass]
public sealed class MirrorPulseCliConflictPagingRegressionTests
{
    private static readonly string[] OriginalFileActions = ["Retry", "KeepLocal", "DeleteLocal", "DeleteRemote"];
    private static readonly string[] UnboundActions = ["Retry"];
    private static readonly string[] DirectoryActions = ["Retry", "KeepBoth"];

    [TestMethod]
    public async Task UploadActionsRequireCurrentOriginalEvidenceAndNeverInferDirectoryFromPath()
    {
        await using var fixture = await Fixture.OpenAsync();
        var id = Guid.NewGuid();
        var instanceId = InstanceId.New();
        var conflict = new MirrorPulseConflictRecord(id, instanceId, id.ToString("D"), "Docs/item",
            MirrorPulseConflictReason.Content, MirrorPulseVersionComparison.Unknown, "local", "version",
            DateTimeOffset.UtcNow, source: MirrorPulseConflictSource.Upload);
        await fixture.Catalog.SaveUploadConflictAsync(conflict);
        var adapter = AdapterId.Parse("example.protocolfixture");
        var instance = new AdapterInstance(adapter, InstallId.New(), instanceId, "Fixture",
            new Dictionary<string, string>(), [], Path.Combine(fixture.Paths.DataRootPath, "files"),
            Path.Combine(fixture.Paths.DataRootPath, "transfers"), true, AdapterLifecycleState.Enabled, null, DateTimeOffset.UtcNow);
        var root = new RootRegistration(adapter, instanceId, RootId.New(), "files", "Docs", "Docs",
            false, RootRegistrationState.Active, DateTimeOffset.UtcNow);
        var topology = new MirrorPulseAdapterTopology([], [instance], [root]);
        async Task<MirrorPulseControlConflict> Read(UploadConflictEvidence evidence) =>
            (await MirrorPulse.Host.MirrorPulseConflictQueries.ReadAsync(fixture.Catalog, new(ConflictId: id), default,
                topology, fixture.Paths, readUpload: (_, _, _) => ValueTask.FromResult(evidence))).Items.Single();
        var missing = await Read(default);
        Assert.IsEmpty(missing.Actions!);
        Assert.AreEqual("ConflictOriginalUnavailable", missing.ActionBlockReason);
        var file = await Read(new(true, false, true, true));
        CollectionAssert.AreEquivalent(OriginalFileActions, file.Actions!.ToArray());
        CollectionAssert.AreEqual(OriginalFileActions, ConflictChoiceText.AvailableActions(file).ToArray());
        foreach (var invalid in new[] { file with { Snapshot = null }, file with { Enabled = false },
            file with { Status = "completed" }, file with { ActionBlockReason = "ConflictAlreadyOwned" } })
            Assert.IsEmpty(ConflictChoiceText.AvailableActions(invalid));
        var inconsistent = file with
        {
            Actions = ["Retry", "Retry", "DeleteRemote", "3", "Defer", "Unknown"],
            BlockedActions = new Dictionary<string, string> { ["DeleteRemote"] = "ConflictRemoteRevisionRequired" }
        };
        Assert.AreEqual("Retry", ConflictChoiceText.AvailableActions(inconsistent).Single());
        Assert.IsEmpty(ConflictChoiceText.AvailableActions(inconsistent with { Source = "CfSharpRemote" }));
        var unbound = await Read(new(true, false, false, false));
        CollectionAssert.AreEqual(UnboundActions, unbound.Actions!.ToArray());
        var directory = await Read(new(true, true, false, true));
        CollectionAssert.AreEquivalent(DirectoryActions, directory.Actions!.ToArray());
        Assert.AreEqual("ConflictDirectoryUnsupported", directory.BlockedActions!["DeleteRemote"]);
        foreach (var locale in ProductText.Languages)
        {
            var text = ProductText.Select(locale.Value, []);
            string revisions = ConflictChoiceText.Revisions(file, text);
            StringAssert.Contains(revisions, text.Format("Conflict.LocalRevision", text.LeftToRight("local")));
            StringAssert.Contains(revisions, text.Format("Conflict.RemoteRevision", text.LeftToRight("version")));
            StringAssert.Contains(ConflictChoiceText.Revisions(file with { LocalRevision = null }, text), text.Get("Conflict.UnknownRevision"));
            Assert.AreEqual(text.Get("Conflict.Side.Remote"), ConflictChoiceText.DescribeSide("remote", text));
            Assert.AreEqual(text.Get("Conflict.Side.Local"), ConflictChoiceText.DescribeSide("Local", text));
            string[] choices = ConflictChoiceText.DescribeUploadChoices(file, text).ToArray();
            Assert.HasCount(3, choices);
            foreach (string action in new[] { "Retry", "DeleteLocal", "DeleteRemote" })
            {
                string line = choices.Single(value => value.StartsWith(text.LeftToRight(action), StringComparison.Ordinal));
                StringAssert.Contains(line, text.Strings["Conflict.Action." + action]);
                StringAssert.Contains(line, text.Strings["Conflict.Confirm" + action]);
            }
            Assert.IsEmpty(ConflictChoiceText.DescribeUploadChoices(missing, text));
            foreach (var restricted in new[] { unbound, directory })
                StringAssert.Contains(ConflictChoiceText.DescribeUploadChoices(restricted, text).Single(), text.Strings["Conflict.ConfirmRetry"]);
        }
        Assert.IsEmpty((await Read(default)).Actions!);
    }

    [TestMethod]
    public async Task MissingRemoteEpochKeepsDetailWithoutAdvertisingDismissal()
    {
        await using var fixture = await Fixture.OpenAsync();
        var id = Guid.Parse(fixture.NewestFirst[0]);
        var conflict = await fixture.Catalog.FindPendingConflictAsync(id, default);
        Assert.IsNotNull(conflict);
        Assert.AreEqual(MirrorPulseConflictSource.CfSharpRemote, conflict.Source);
        var adapter = AdapterId.Parse("example.protocolfixture");
        var instance = new AdapterInstance(adapter, InstallId.New(), conflict.InstanceId, "Fixture",
            new Dictionary<string, string>(), [], Path.Combine(fixture.Paths.DataRootPath, "files"),
            Path.Combine(fixture.Paths.DataRootPath, "transfers"), true, AdapterLifecycleState.Enabled, null, DateTimeOffset.UtcNow);
        var root = new RootRegistration(adapter, conflict.InstanceId, RootId.New(), "files", "Files", "Files",
            false, RootRegistrationState.Active, DateTimeOffset.UtcNow);
        var topology = new MirrorPulseAdapterTopology([], [instance], [root]);
        foreach (bool present in new[] { true, false })
        {
            var result = await MirrorPulse.Host.MirrorPulseConflictQueries.ReadAsync(fixture.Catalog,
                new(ConflictId: id), default, topology, fixture.Paths, (_, _) => ValueTask.FromResult((present, false, false)));
            var row = result.Items.Single();
            Assert.IsTrue(row.Enabled);
            Assert.AreEqual(conflict.RelativePath, row.RelativePath);
            Assert.AreEqual(MirrorPulseProductCatalog.ConflictSnapshot(conflict), row.Snapshot);
            Assert.AreEqual(present ? null : "ConflictRemoteEvidenceUnavailable", row.ActionBlockReason);
            Assert.IsNotNull(row.BlockedActions);
            Assert.HasCount(present ? 5 : 6, row.BlockedActions);
            foreach (string action in new[] { "Retry", "DeleteLocal", "DeleteRemote" })
                Assert.AreEqual("ConflictUploadRequired", row.BlockedActions[action]);
            Assert.IsTrue(ConflictChoiceText.DescribeUnavailable(row)
                .Any(text => text.Contains("needs an original upload", StringComparison.Ordinal)));
            Assert.IsFalse(row.BlockedActions.ContainsKey("Defer"));
            if (present) Assert.AreEqual("KeepLocal", row.Actions!.Single());
            else Assert.IsEmpty(row.Actions!);
        }
    }

    [TestMethod]
    public async Task HistoryBindsExactCommandsAndDoesNotShiftAfterConcurrentAdmissions()
    {
        await using var fixture = await Fixture.OpenAsync();
        var ids = fixture.NewestFirst.Take(3).Select(Guid.Parse).ToArray();
        var commands = ids.Select(id => new ConflictRequest(Guid.NewGuid(), id, MirrorPulseConflictAction.Retry)).ToArray();
        foreach (var request in commands.Take(2)) await fixture.Catalog.EnqueueConflictRequestAsync(request);
        var first = await fixture.Client.QueryConflictsAsync(new(1, History: true));
        Assert.AreEqual(commands[1].CommandId, first.Items.Single().Operation!.CommandId);
        Assert.IsNotNull(first.NextCursor);
        await fixture.Catalog.EnqueueConflictRequestAsync(commands[2]);
        var last = await fixture.Client.QueryConflictsAsync(new(1, first.NextCursor, History: true));
        Assert.IsNull(last.NextCursor);
        Assert.AreEqual(commands[0].CommandId, last.Items.Single().Operation!.CommandId);
        var exact = await fixture.Client.QueryConflictsAsync(new(1, null, ids[0], OperationId: commands[0].CommandId));
        Assert.IsTrue(exact.Items.Single().CanCancel);
        Assert.AreEqual("queued", exact.Items.Single().Status);
        Assert.AreEqual("ConflictHistoryReadOnly", exact.Items.Single().ActionBlockReason);
        var waiting = exact.Items.Single() with
        {
            Status = "executing",
            Operation = exact.Items.Single().Operation! with { ErrorCode = "ConflictRecoveryPending" }
        };
        var chinese = MirrorPulse.Core.Localization.ProductText.Select("zh-CN", []);
        Assert.AreEqual(chinese.Get("Operation.State.pending"), ConflictChoiceText.DescribeStatus(waiting, chinese));
        Assert.AreEqual(ConflictChoiceText.Explain("ConflictHistoryReadOnly"),
            ConflictChoiceText.DescribeUnavailable(exact.Items.Single()).Single());
        Assert.IsEmpty(exact.Items.Single().Actions!);
        Assert.IsEmpty((await fixture.Client.QueryConflictsAsync(new(1, null, ids[1], OperationId: commands[0].CommandId))).Items);
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => fixture.Catalog.ReadConflictHistoryAsync(1, "h:01"));
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => fixture.Catalog.ReadConflictHistoryAsync(1001, null));
    }

    [TestMethod]
    public async Task ExactLookupShowsVerifiedCopyWithoutAnActiveAdapterOrRemoteSource()
    {
        await using var fixture = await Fixture.OpenAsync();
        var id = Guid.Parse(fixture.NewestFirst[^1]);
        var original = (await fixture.Catalog.FindPendingConflictAsync(id))!;
        var store = new MirrorPulseConflictCopyStore(fixture.Paths);
        var path = await store.PreserveAsync(original, MirrorPulseConflictPreservedSide.Local,
            _ => ValueTask.FromResult<Stream>(new MemoryStream("offline copy"u8.ToArray())));
        await fixture.Catalog.SetConflictSnoozedAsync(id, true);
        var detail = await fixture.Client.GetConflictAsync(id);
        Assert.IsNull(detail.NextCursor);
        var item = detail.Items.Single();
        Assert.AreEqual(id.ToString("D"), item.ConflictId);
        Assert.IsFalse(item.Enabled);
        Assert.IsTrue(item.Snoozed);
        Assert.IsEmpty(item.Actions!);
        Assert.AreEqual(path, item.Copies!.Single().Path);
        Assert.AreEqual(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("offline copy"u8)), item.Copies!.Single().Sha256);
        await File.WriteAllTextAsync(path, "changed copy");
        Assert.IsEmpty((await fixture.Client.GetConflictAsync(id)).Items.Single().Copies!);
        Assert.IsFalse(Directory.Exists(fixture.Paths.SyncRootPath));
    }

    [TestMethod]
    public async Task OriginalFirstConflictPageStillReadsBothRealCatalogFamilies()
    {
        await using var fixture = await Fixture.OpenAsync();
        var first = await fixture.Client.GetConflictsAsync(limit: 2);
        CollectionAssert.AreEqual(fixture.NewestFirst.Take(2).ToArray(), first.Items.Select(item => item.ConflictId).ToArray());
        Assert.IsNotNull(first.NextCursor);
        Assert.AreEqual(2, first.Items.Select(item => item.Source).Distinct().Count());
    }

    [TestMethod]
    [DataRow(2)]
    [DataRow(4)]
    public async Task ReturnedConflictCursorMustAdvanceTheActualHostQueryAcrossItsCatalog(int count)
    {
        await using var fixture = await Fixture.OpenAsync();
        var first = await fixture.Client.GetConflictsAsync(limit: count);
        var second = await fixture.Client.GetConflictsAsync(limit: count, cursor: first.NextCursor);
        Console.WriteLine($"ConflictPagingActual: pageSize={count}; firstCount={first.Items.Count}; secondCount={second.Items.Count}; " +
            $"samePage={first.Items.SequenceEqual(second.Items)}; nativeExecuted=False; hostProcessStarted=False.");
        CollectionAssert.AreEqual(fixture.NewestFirst.Skip(count).Take(count).ToArray(), second.Items.Select(item => item.ConflictId).ToArray(),
            "The actual Host query must apply the cursor it returned, rather than repeat the first page.");
        Assert.IsEmpty(first.Items.Select(item => item.ConflictId).Intersect(second.Items.Select(item => item.ConflictId)));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CliShowMustFindAKnownConflictAfterTheFirstHundredRecords(bool json)
    {
        await using var fixture = await Fixture.OpenAsync();
        string wanted = fixture.NewestFirst[^1];
        string[] arguments = json
            ? ["--no-start", "--json", "conflict", "show", "--conflict-id", wanted]
            : ["--no-start", "conflict", "show", "--conflict-id", wanted];
        using var output = new StringWriter(); using var error = new StringWriter();
        int exit = await MirrorPulseCliApplication.RunAsync(arguments, output, error,
            hostOperations: fixture.Operations, isPlatformSupported: () => true);
        Assert.AreEqual(0, exit); Assert.AreEqual(string.Empty, error.ToString());
        if (json)
        {
            using var document = JsonDocument.Parse(output.ToString());
            Assert.AreEqual(wanted, document.RootElement.GetProperty("data").GetProperty("conflictId").GetString());
        }
        else StringAssert.Contains(output.ToString(), wanted);
        Assert.IsFalse(File.Exists(fixture.Paths.CfSharpStateDatabasePath));
        Assert.IsFalse(Directory.Exists(fixture.Paths.SyncRootPath));
    }

    [TestMethod]
    [DataRow(false, "en-US", "This conflict changed. Open it again before choosing an action.")]
    [DataRow(false, "zh-CN", "此冲突已更新。重新打开后再选择操作。")]
    [DataRow(true, "zh-CN", null)]
    public async Task FailedCommandUsesTheSharedExplanationAndKeepsItsMachineReason(bool json, string language, string? explanation)
    {
        await using var fixture = await Fixture.OpenAsync(conflictCount: 1);
        string id = fixture.NewestFirst[0];
        var operation = Guid.NewGuid();
        string[] resolve = ["--no-start", "--language", language, "conflict", "resolve", "--conflict-id", id, "--action", "Retry", "--operation-id", operation.ToString("D")];
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = await MirrorPulseCliApplication.RunAsync(json ? ["--json", .. resolve] : resolve, output, error,
            hostOperations: fixture.Operations, isPlatformSupported: () => true);
        Assert.AreEqual(MirrorPulseControlExitCodes.Conflict, exit);
        Assert.AreEqual(string.Empty, error.ToString());
        if (json)
        {
            using var document = JsonDocument.Parse(output.ToString());
            var reply = document.RootElement.GetProperty("data").GetProperty("conflictCommand");
            Assert.AreEqual(operation, reply.GetProperty("commandId").GetGuid());
            Assert.AreEqual("ConflictSnapshotChanged", reply.GetProperty("errorCode").GetString());
        }
        else
            StringAssert.Contains(output.ToString(), explanation!);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string _root;
        private readonly MirrorPulseProductCatalog _catalog;
        private readonly CancellationTokenSource _shutdown = new();
        private readonly Task _serve;
        internal MirrorPulseProductCatalog Catalog => _catalog;
        internal MirrorPulseStoragePaths Paths { get; }
        internal MirrorPulseControlClient Client { get; }
        internal MirrorPulseCliHostOperations Operations { get; }
        internal IReadOnlyList<string> NewestFirst { get; }

        private Fixture(string root, MirrorPulseStoragePaths paths, MirrorPulseProductCatalog catalog, IReadOnlyList<string> order)
        {
            _root = root; Paths = paths; _catalog = catalog; NewestFirst = order;
            var dispatcher = new MirrorPulseControlDispatcher();
            dispatcher.Register<ConflictListArguments, MirrorPulseControlConflictList>(MirrorPulseControlCommands.ConflictList,
                async (arguments, token) => await MirrorPulse.Host.MirrorPulseConflictQueries.ReadAsync(catalog, arguments, token, paths: paths));
            dispatcher.Register<ConflictResolveArguments, MirrorPulseAppStatusResponse>(MirrorPulseControlCommands.ConflictResolve,
                (arguments, _) => new(new MirrorPulseAppStatusResponse(0, 0, [], [],
                    ConflictCommand: new(arguments.CommandId!.Value, arguments.ConflictId, "failed", ErrorCode: "ConflictSnapshotChanged"))));
            string pipe = "MirrorPulse-conflict-paging-" + Guid.NewGuid().ToString("N");
            _serve = new MirrorPulseControlPipeServer(dispatcher.DispatchAsync, pipe).ServeAsync(_shutdown.Token);
            Client = new(new MirrorPulseControlClientOptions { PipeName = pipe });
            Operations = new(new MirrorPulseHostStartupOptions(), Client);
        }

        internal static async Task<Fixture> OpenAsync(int conflictCount = 106)
        {
            string root = Path.Combine(Path.GetTempPath(), "MirrorPulse-conflict-paging-" + Guid.NewGuid().ToString("N"));
            var paths = new MirrorPulseStoragePaths(Path.Combine(root, "sync"), Path.Combine(root, "data"));
            var catalog = await MirrorPulseProductCatalog.OpenAsync(paths);
            var ids = new List<string>(); var instance = InstanceId.New();
            var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            for (int index = 0; index < conflictCount; index++)
            {
                var record = new MirrorPulseConflictRecord(Guid.NewGuid(), instance, "synthetic-" + index,
                    "Docs/synthetic-" + index + ".txt", MirrorPulseConflictReason.Content, MirrorPulseVersionComparison.Unknown,
                    "local", "remote", start.AddTicks(index),
                    source: index % 2 == 0 ? MirrorPulseConflictSource.Upload : MirrorPulseConflictSource.CfSharpRemote);
                if (record.Source == MirrorPulseConflictSource.Upload) await catalog.SaveUploadConflictAsync(record);
                else await catalog.SaveRemoteConflictProjectionAsync(record);
                ids.Add(record.ConflictId.ToString("D"));
            }
            ids.Reverse(); return new(root, paths, catalog, ids);
        }

        public async ValueTask DisposeAsync()
        {
            _shutdown.Cancel(); await _serve; await Operations.DisposeAsync();
            await _catalog.DisposeAsync(); _shutdown.Dispose();
            string temporary = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!Path.GetFullPath(_root).StartsWith(temporary + "MirrorPulse-conflict-paging-", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The owned paging fixture escaped its temporary parent.");
            Directory.Delete(_root, recursive: true);
        }
    }
}
