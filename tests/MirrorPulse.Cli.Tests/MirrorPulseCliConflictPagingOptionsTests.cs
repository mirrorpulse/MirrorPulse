using System.Text.Json;
using MirrorPulse.Cli;
using MirrorPulse.Control.Client;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Control.Dispatch;
using MirrorPulse.Control.Transport;

namespace MirrorPulse.Cli.Tests;

[TestClass]
public sealed class MirrorPulseCliConflictPagingOptionsTests
{
    private static readonly string[] Versions = ["1", "2"];

    [TestMethod]
    public async Task VersionedRootRuntimeAndOperationEnvelopesPreserveLegacyData()
    {
        const string id = "045246a1-2b4f-41b8-81a6-8e5b1c859eb1";
        var dispatcher = new MirrorPulseControlDispatcher();
        dispatcher.Register<ControlEmptyArguments, MirrorPulseHostStatus>(MirrorPulseControlCommands.HostStatus,
            (_, _) => ValueTask.FromResult(new MirrorPulseHostStatus("Running", 42, "host", DateTimeOffset.UnixEpoch, true, true)));
        dispatcher.Register<ControlEmptyArguments, IReadOnlyList<MirrorPulseControlRootStatus>>(MirrorPulseControlCommands.RootList,
            (_, _) => ValueTask.FromResult<IReadOnlyList<MirrorPulseControlRootStatus>>(
                [new(new("a", "i", "r", "key", "Local", "dir", false, "Active", DateTimeOffset.UnixEpoch), "Current", false, null)]));
        dispatcher.Register<OperationIdArguments, MirrorPulseControlOperation>(MirrorPulseControlCommands.OperationGet,
            (_, _) => ValueTask.FromResult(new MirrorPulseControlOperation(id, "sync.refresh", "root", "completed", 3)));
        await WithPipeAsync(dispatcher, async operations =>
        {
            foreach (var (command, type, expected) in new[]
            {
                ("host status", "runtime", """{"state":"Running","processId":42,"controlPipeName":"host","startedAt":"1970-01-01T00:00:00+00:00","canStop":true,"canRestart":true}"""),
                ("root list", "roots", """[{"root":{"adapterId":"a","instanceId":"i","rootId":"r","uniquenessKey":"key","label":"Local","directoryName":"dir","customEntry":false,"state":"Active","registeredAt":"1970-01-01T00:00:00+00:00"},"syncState":"Current","requiresFullRescan":false}]"""),
                ("operation get --operation-id " + id, "operation", """{"operationId":"045246a1-2b4f-41b8-81a6-8e5b1c859eb1","action":"sync.refresh","targetId":"root","state":"completed","cursor":3,"reset":false}""")
            })
            {
                foreach (string version in Versions)
                {
                    using var output = new StringWriter();
                    int exit = await MirrorPulseCliApplication.RunAsync(
                        [version == "1" ? "--json" : "--json=2", "--no-start", .. command.Split(' ')],
                        output, TextWriter.Null, operations, () => true);
                    Assert.AreEqual(0, exit, command);
                    using var json = JsonDocument.Parse(output.ToString());
                    var root = json.RootElement;
                    Assert.AreEqual(version, root.GetProperty("schemaVersion").GetString());
                    Assert.AreEqual(expected, root.GetProperty("data").GetRawText());
                    Assert.AreEqual(version == "2", root.TryGetProperty("payloadType", out var payload));
                    Assert.AreEqual(version == "2", root.TryGetProperty("payloadVersion", out var number));
                    if (version == "1") continue;
                    Assert.AreEqual(type, payload.GetString());
                    Assert.AreEqual(1, number.GetInt32());
                    if (type == "operation") Assert.IsTrue(root.GetProperty("terminal").GetBoolean());
                }
            }
        });
    }

    [TestMethod]
    public async Task VersionedPageAndLegacyEnvelopeMatchTheirPublishedShapes()
    {
        var dispatcher = new MirrorPulseControlDispatcher();
        dispatcher.Register<ConflictListArguments, MirrorPulseControlConflictList>(MirrorPulseControlCommands.ConflictList,
            (_, _) => ValueTask.FromResult(new MirrorPulseControlConflictList([], "next")));
        await WithPipeAsync(dispatcher, async operations =>
        {
            foreach (var (option, expected) in new[]
            {
                ("--json", """{"schemaVersion":"1","kind":"result","data":{"items":[],"nextCursor":"next"}}"""),
                ("--json=2", """{"schemaVersion":"2","kind":"result","payloadType":"conflicts","payloadVersion":1,"page":{"count":0,"nextCursor":"next","hasMore":true},"data":{"items":[],"nextCursor":"next"}}""")
            })
            {
                using var output = new StringWriter();
                int exit = await MirrorPulseCliApplication.RunAsync([option, "--no-start", "conflict", "list"],
                    output, TextWriter.Null, operations, () => true);
                Assert.AreEqual(0, exit);
                Assert.AreEqual(expected, output.ToString().Trim());
            }
        });
        using var error = new StringWriter();
        Assert.AreEqual(1, await MirrorPulseCliApplication.RunAsync(["--json=2", "unknown"], TextWriter.Null, error));
        Assert.AreEqual("""{"schemaVersion":"2","kind":"error","exitCode":1,"code":"mp.cli.usage","message":"Unknown command."}""",
            error.ToString().Trim());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ListPassesBoundedLimitAndOpaqueCursorThroughThePipeAndReportsTheNextCursor(bool json)
    {
        int calls = 0; var dispatcher = new MirrorPulseControlDispatcher();
        dispatcher.Register<ConflictListArguments, MirrorPulseControlConflictList>(MirrorPulseControlCommands.ConflictList, (arguments, _) =>
        {
            Assert.AreEqual(json, arguments.History); Assert.AreEqual(7, arguments.Limit); Assert.AreEqual("opaque-original", arguments.Cursor); calls++;
            return ValueTask.FromResult(new MirrorPulseControlConflictList([], "opaque-next"));
        });
        await WithPipeAsync(dispatcher, async operations =>
        {
            using var output = new StringWriter(); using var error = new StringWriter();
            string[] prefix = json ? ["--no-start", "--json"] : ["--no-start"];
            string[] arguments = [.. prefix, "conflict", "list", "--limit=7", "--cursor", "opaque-original"];
            if (json) arguments = [.. arguments, "--history"];
            Assert.AreEqual(0, await MirrorPulseCliApplication.RunAsync(arguments, output, error, operations, () => true));
            Assert.AreEqual(string.Empty, error.ToString());
            if (json)
            {
                using var document = JsonDocument.Parse(output.ToString());
                Assert.AreEqual("opaque-next", document.RootElement.GetProperty("data").GetProperty("nextCursor").GetString());
            }
            else StringAssert.Contains(output.ToString(), "opaque-next");
        });
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    [DataRow("--history|--history")]
    [DataRow("--history=true")]
    [DataRow("--limit|0")]
    [DataRow("--limit|1001")]
    [DataRow("--limit|invalid")]
    [DataRow("--limit")]
    [DataRow("--limit|1|--limit|2")]
    [DataRow("--cursor|")]
    [DataRow("--cursor|first|--cursor|second")]
    [DataRow("--unknown|value")]
    public async Task InvalidListOptionsAreRejectedBeforeAnyHostRequest(string encoded)
    {
        int calls = 0; var dispatcher = new MirrorPulseControlDispatcher();
        dispatcher.Register<ConflictListArguments, MirrorPulseControlConflictList>(MirrorPulseControlCommands.ConflictList, (_, _) =>
        { calls++; return ValueTask.FromResult(new MirrorPulseControlConflictList([])); });
        await WithPipeAsync(dispatcher, async operations =>
        {
            using var output = new StringWriter(); using var error = new StringWriter();
            string[] arguments = ["--no-start", "--json", "conflict", "list", .. encoded.Split('|')];
            Assert.AreEqual(2, await MirrorPulseCliApplication.RunAsync(arguments, output, error, operations, () => true));
            Assert.AreEqual(string.Empty, output.ToString()); Assert.IsFalse(string.IsNullOrEmpty(error.ToString()));
        });
        Assert.AreEqual(0, calls);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ShowRejectsARepeatedOrCyclicHostCursorWithoutAnotherRequest(bool cycle)
    {
        int calls = 0; var dispatcher = new MirrorPulseControlDispatcher();
        dispatcher.Register<ConflictListArguments, MirrorPulseControlConflictList>(MirrorPulseControlCommands.ConflictList, (_, _) =>
        {
            calls++; return ValueTask.FromResult(new MirrorPulseControlConflictList([], cycle && calls == 2 ? "second" : "first"));
        });
        await WithPipeAsync(dispatcher, async operations =>
        {
            using var output = new StringWriter(); using var error = new StringWriter();
            string[] arguments = ["--no-start", "conflict", "show", "--conflict-id", Guid.NewGuid().ToString("D")];
            int exit = await MirrorPulseCliApplication.RunAsync(["--json", .. arguments], output, error, operations, () => true);
            Assert.AreEqual(70, exit);
            Assert.AreEqual(string.Empty, output.ToString());
            using var document = System.Text.Json.JsonDocument.Parse(error.ToString());
            Assert.AreEqual("mp.control.invalidResponse", document.RootElement.GetProperty("code").GetString());
        });
        Assert.AreEqual(cycle ? 3 : 2, calls);
    }

    private static async Task WithPipeAsync(MirrorPulseControlDispatcher dispatcher, Func<MirrorPulseCliHostOperations, Task> action)
    {
        string pipe = "MirrorPulse-conflict-options-" + Guid.NewGuid().ToString("N"); using var shutdown = new CancellationTokenSource();
        shutdown.CancelAfter(TimeSpan.FromSeconds(45));
        // Paging semantics need real pipe exchanges, not the production five-second
        // frame deadline while other CI processes contend for the same runner.
        Task serve = new MirrorPulseControlPipeServer(dispatcher.DispatchAsync, pipe, new()
        {
            FrameReadTimeout = TimeSpan.FromSeconds(15),
            FrameWriteTimeout = TimeSpan.FromSeconds(15),
            ConnectionTimeout = TimeSpan.FromSeconds(30),
        }).ServeAsync(shutdown.Token);
        var client = new MirrorPulseControlClient(new MirrorPulseControlClientOptions
        {
            PipeName = pipe,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            RequestTimeout = TimeSpan.FromSeconds(15),
        });
        await using var operations = new MirrorPulseCliHostOperations(new MirrorPulseHostStartupOptions(), client);
        try { await action(operations); } finally { shutdown.Cancel(); await serve; }
    }
}
