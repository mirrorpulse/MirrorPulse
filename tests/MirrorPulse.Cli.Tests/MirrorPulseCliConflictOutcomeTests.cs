using System.Text.Json;
using MirrorPulse.Cli;
using MirrorPulse.Control.Client;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Control.Dispatch;
using MirrorPulse.Control.Transport;
using MirrorPulse.Core.Conflicts;
using MirrorPulse.Core.Host;

namespace MirrorPulse.Cli.Tests;

[TestClass]
public sealed class MirrorPulseCliConflictOutcomeTests
{
    [TestMethod]
    [DataRow("resolved", 0, false, "DeleteLocal")]
    [DataRow("resolved", 0, false, "DeleteRemote")]
    [DataRow("pending", 11, false)]
    [DataRow("resolved", 0, true)]
    [DataRow("failed", 7, true)]
    [DataRow("resolved", 0, false)]
    [DataRow("failed", 7, false)]
    public async Task CliReportsActualHostCommandStateThroughCurrentUserPipe(string state, int expectedExit, bool wait, string action = "Retry")
    {
        Guid conflictId = Guid.NewGuid();
        Guid commandId = Guid.NewGuid();
        string pipe = "MirrorPulse-conflict-cli-test-" + Guid.NewGuid().ToString("N");
        bool deletion = action != "Retry";
        int calls = 0;
        var dispatcher = new MirrorPulseControlDispatcher();
        dispatcher.Register<ConflictResolveArguments, MirrorPulseAppStatusResponse>(MirrorPulseControlCommands.ConflictResolve,
            (arguments, _) =>
            {
                Assert.AreEqual(conflictId, arguments.ConflictId);
                Assert.AreEqual(commandId, arguments.CommandId);
                string? observedSnapshot = arguments.ExpectedSnapshot;
                calls++;
                Assert.AreEqual(action, arguments.Action.ToString());
                Assert.AreEqual(deletion, arguments.ConfirmedDeletion);
                if (wait || deletion) Assert.AreEqual(new string('A', 64), observedSnapshot);
                else Assert.IsNull(arguments.ExpectedSnapshot);
                return ValueTask.FromResult(new MirrorPulseAppStatusResponse(1, 1, [], [],
                    ConflictCommand: new MirrorPulseConflictCommandResult(commandId, conflictId, wait ? "pending" : state)));
            });
        int reads = 0;
        dispatcher.Register<OperationIdArguments, MirrorPulseControlOperation>(MirrorPulseControlCommands.OperationWatch,
            (request, _) =>
            {
                Assert.AreEqual(commandId.ToString("D"), request.OperationId);
                return ValueTask.FromResult(new MirrorPulseControlOperation(request.OperationId, "Retry",
                    conflictId.ToString("D"), request.After == 0 ? "pending" : state, request.After + 1));
            });
        dispatcher.Register<ConflictListArguments, MirrorPulseControlConflictList>(MirrorPulseControlCommands.ConflictList,
            (request, _) =>
            {
                Assert.AreEqual(commandId, request.OperationId);
                Assert.AreEqual(conflictId, request.ConflictId);
                reads++;
                var row = new MirrorPulseControlConflict(conflictId.ToString("D"), "instance", "item", "changed",
                    state, "remote", null, null, DateTimeOffset.UnixEpoch)
                { Operation = new(commandId, conflictId, state) };
                return ValueTask.FromResult(new MirrorPulseControlConflictList([row], null));
            });
        using var shutdown = new CancellationTokenSource();
        var server = new MirrorPulseControlPipeServer(dispatcher.DispatchAsync, pipe);
        Task serve = server.ServeAsync(shutdown.Token);
        var client = new MirrorPulseControlClient(new MirrorPulseControlClientOptions { PipeName = pipe });
        await using var operations = new MirrorPulseCliHostOperations(new MirrorPulseHostStartupOptions(), client);
        try
        {
            foreach (bool json in new[] { false, true })
            {
                using var output = new StringWriter();
                using var error = new StringWriter();
                string[] arguments = json
                    ? ["--no-start", "--json", "conflict", "resolve", "--conflict-id", conflictId.ToString("D"), "--action", action, "--operation-id", commandId.ToString("D")]
                    : ["--no-start", "conflict", "resolve", "--conflict-id", conflictId.ToString("D"), "--action", action, "--operation-id", commandId.ToString("D")];
                if (deletion)
                {
                    string snapshot = new('A', 64);
                    foreach (string[] invalid in new string[][] {
                        [.. arguments, "--confirm"], [.. arguments, "--snapshot", snapshot],
                        [.. arguments, "--snapshot", snapshot, "--confirm", "--confirm"],
                        [.. arguments[..^2], "--snapshot", snapshot, "--confirm"] })
                    {
                        using var rejected = new StringWriter();
                        using var reason = new StringWriter();
                        Assert.AreEqual(2, await MirrorPulseCliApplication.RunAsync(invalid, rejected, reason,
                            hostOperations: operations, isPlatformSupported: () => true));
                    }
                    arguments = [.. arguments, "--snapshot", snapshot, "--confirm"];
                }
                if (wait) arguments = [.. arguments, "--snapshot", new string('A', 64), "--wait"];
                int exit = await MirrorPulseCliApplication.RunAsync(arguments, output, error, hostOperations: operations, isPlatformSupported: () => true);
                Assert.AreEqual(expectedExit, exit);
                Assert.AreEqual(string.Empty, error.ToString());
                if (state != "resolved") Assert.IsFalse(output.ToString().Contains("resolved", StringComparison.OrdinalIgnoreCase));
                if (json)
                {
                    using JsonDocument result = JsonDocument.Parse(output.ToString());
                    JsonElement outcome = result.RootElement.GetProperty("data").GetProperty("conflictCommand");
                    Assert.AreEqual(state, outcome.GetProperty("state").GetString());
                    Assert.AreEqual(commandId, outcome.GetProperty("commandId").GetGuid());
                }
                else if (state != "resolved") StringAssert.Contains(output.ToString(), commandId.ToString("D"));
            }
            Assert.AreEqual(2, calls);
            Assert.AreEqual(wait ? 2 : 0, reads);
        }
        finally { shutdown.Cancel(); await serve; }
    }
}
