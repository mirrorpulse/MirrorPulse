using System.Text.Json;
using MirrorPulse.Cli;
using MirrorPulse.Control.Client;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Control.Dispatch;
using MirrorPulse.Control.Transport;

namespace MirrorPulse.Cli.Tests;

[TestClass]
public sealed class OperationWatchTests
{
    [TestMethod]
    public async Task ReconnectUsesLastDeliveredCursorAndSkipsHeartbeats()
    {
        var dispatcher = new MirrorPulseControlDispatcher();
        var cursors = new List<long>();
        var id = Guid.NewGuid();
        dispatcher.Register<OperationIdArguments, MirrorPulseControlOperation>(MirrorPulseControlCommands.OperationWatch,
            (request, _) =>
            {
                cursors.Add(request.After!.Value);
                if (cursors.Count == 2) throw new IOException();
                bool done = cursors.Count >= 4;
                return ValueTask.FromResult(new MirrorPulseControlOperation(request.OperationId, "refresh", "all",
                    done ? "completed" : "running", done ? 5 : 4));
            });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        string pipe = "MirrorPulse-watch-" + Guid.NewGuid().ToString("N");
        Task serve = new MirrorPulseControlPipeServer(dispatcher.DispatchAsync, pipe).ServeAsync(deadline.Token);
        try
        {
            var client = new MirrorPulseControlClient(new MirrorPulseControlClientOptions { PipeName = pipe });
            await using var operations = new MirrorPulseCliHostOperations(new MirrorPulseHostStartupOptions(), client);
            using var output = new StringWriter();
            using var error = new StringWriter();
            int exit = await MirrorPulseCliApplication.RunAsync(["--no-start", "--json", "operation", "watch",
                "--operation-id", id.ToString("D"), "--cursor", "3"], output, error, operations, () => true, deadline.Token);
            Assert.AreEqual(0, exit, error.ToString());
            CollectionAssert.AreEqual(new long[] { 3, 4, 4, 4 }, cursors);
            var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Assert.AreEqual(2, lines.Length);
            for (int i = 0; i < lines.Length; i++)
            {
                using var document = JsonDocument.Parse(lines[i]);
                Assert.AreEqual(4 + i, document.RootElement.GetProperty("data").GetProperty("cursor").GetInt32());
            }
        }
        finally { deadline.Cancel(); await serve; }
    }
}
