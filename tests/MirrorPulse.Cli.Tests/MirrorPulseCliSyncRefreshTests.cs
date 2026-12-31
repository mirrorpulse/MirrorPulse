using MirrorPulse.Cli;
using MirrorPulse.Control.Client;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Control.Dispatch;
using MirrorPulse.Control.Transport;
using MirrorPulse.Core.Host;

namespace MirrorPulse.Cli.Tests;

[TestClass]
public sealed class MirrorPulseCliSyncRefreshTests
{
    [TestMethod]
    [DataRow("pin", MirrorPulseControlCommands.PinFile)]
    [DataRow("free-space", MirrorPulseControlCommands.FreeSpace)]
    public async Task FileAvailabilityUsesTheSharedDurableCommand(string verb, string action)
    {
        string pipe = "MirrorPulse-file-availability-" + Guid.NewGuid().ToString("N");
        var dispatcher = new MirrorPulseControlDispatcher();
        var observed = new TaskCompletionSource<OperationStartArguments>(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcher.Register<OperationStartArguments, MirrorPulseControlOperation>(MirrorPulseControlCommands.OperationStart, (request, _) =>
        {
            observed.TrySetResult(request);
            return ValueTask.FromResult(new MirrorPulseControlOperation(request.OperationId.ToString("D"),
                request.Action, "digest", "completed"));
        });
        using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var server = new MirrorPulseControlPipeServer(dispatcher.DispatchAsync, pipe);
        Task serving = server.ServeAsync(shutdown.Token);
        var client = new MirrorPulseControlClient(new() { PipeName = pipe, ExpectedHostProcessId = Environment.ProcessId });
        await using var operations = new MirrorPulseCliHostOperations(new MirrorPulseHostStartupOptions(), client);
        try
        {
            Guid id = Guid.NewGuid();
            const string path = "Storage/Private document.txt";
            using var output = new StringWriter();
            using var error = new StringWriter();
            int exit = await MirrorPulseCliApplication.RunAsync(
                ["--json", "--no-start", "sync", verb, "--path", path, "--operation-id", id.ToString("D"), "--wait"],
                output, error, hostOperations: operations, isPlatformSupported: () => true, cancellationToken: shutdown.Token);
            Assert.AreEqual(0, exit, error.ToString());
            Assert.AreEqual(new OperationStartArguments(id, action, RelativePath: path), await observed.Task.WaitAsync(shutdown.Token));
            StringAssert.Contains(output.ToString(), id.ToString("D"));
            Assert.IsFalse(output.ToString().Contains(path, StringComparison.Ordinal));
        }
        finally { await shutdown.CancelAsync(); await serving; }
    }

    [TestMethod]
    [DataRow(true, "en-US", "Pending local operations:", "Remote scan:", "Next attempt:",
        "Requested Enabled (2.0.0) · Connected (1.9.0) · Package change pending")]
    [DataRow(false, "fr-FR", "Opérations locales en attente", "Analyse distante", "Prochaine tentative",
        "État demandé Activé (2.0.0) · Connecté (1.9.0) · Modification du paquet en attente")]
    [DataRow(true, "zh-CN", "待处理的本地操作", "远端扫描", "下次尝试",
        "预期 已启用（2.0.0） · 已连接 (1.9.0) · 包变更待应用")]
    public async Task SyncRefreshSendsTheRetryChoiceAndShowsTheRootStatus(bool force, string language, string summary,
        string scan, string retry, string deployment)
    {
        string pipe = "MirrorPulse-cli-sync-refresh-" + Guid.NewGuid().ToString("N");
        var instance = new MirrorPulseAppInstanceStatus(Guid.NewGuid().ToString("D"), "Documents", true, "Connected", null, null, null)
        {
            RemotePolling = [new(Guid.NewGuid().ToString("D"), "Retrying", "RootOffline", DateTimeOffset.UtcNow.AddSeconds(30), null)],
            Deployment = new(MirrorPulseDeploymentDesiredState.Enabled, Guid.NewGuid().ToString("D"), "2.0.0", null,
                MirrorPulseDeploymentEffectiveState.Connected, Guid.NewGuid().ToString("D"), "1.9.0", null,
                Guid.NewGuid().ToString("D"), MirrorPulseDeploymentStateReason.PackageChangePending),
        };
        var observed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dispatcher = new MirrorPulseControlDispatcher();
        dispatcher.Register<SyncRefreshArguments, MirrorPulseAppStatusResponse>(MirrorPulseControlCommands.SyncRefresh, (arguments, _) =>
        {
            observed.TrySetResult(arguments.Force);
            return ValueTask.FromResult<MirrorPulseAppStatusResponse>(new(0, 0, [instance], []));
        });
        using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var server = new MirrorPulseControlPipeServer(dispatcher.DispatchAsync, pipe);
        Task serving = server.ServeAsync(shutdown.Token);
        var client = new MirrorPulseControlClient(new() { PipeName = pipe, ExpectedHostProcessId = Environment.ProcessId });
        await using var operations = new MirrorPulseCliHostOperations(new MirrorPulseHostStartupOptions(), client);
        try
        {
            string[] arguments = force ? ["--no-start", "--language", language, "sync", "refresh", "--force"] :
                ["--no-start", "--language", language, "sync", "refresh"];
            using var output = new StringWriter();
            using var error = new StringWriter();
            int exit = await MirrorPulseCliApplication.RunAsync(arguments, output, error, hostOperations: operations,
                isPlatformSupported: () => true, cancellationToken: shutdown.Token);
            Assert.AreEqual(0, exit, error.ToString());
            Assert.AreEqual(force, await observed.Task.WaitAsync(shutdown.Token));
            string display = output.ToString();
            StringAssert.Contains(display, summary);
            StringAssert.Contains(display, scan);
            StringAssert.Contains(display, "Retrying (RootOffline)");
            StringAssert.Contains(display, retry);
            StringAssert.Contains(display, deployment);
        }
        finally { await shutdown.CancelAsync(); await serving; }
    }
}
