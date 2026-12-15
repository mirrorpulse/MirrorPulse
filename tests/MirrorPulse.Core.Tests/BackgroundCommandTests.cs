using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.State;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class BackgroundCommandTests
{
    [TestMethod]
    [DataRow("sync.pin")]
    [DataRow("sync.free-space")]
    public async Task AvailabilityCancellationCannotUndoAnAdmittedNativeEffect(string action)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        string root = Directory.CreateTempSubdirectory("mp-availability-").FullName;
        try
        {
            var paths = new MirrorPulseStoragePaths(Path.Combine(root, "sync"), Path.Combine(root, "state"));
            Guid id = Guid.NewGuid();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int calls = 0;
            async Task Change(BackgroundCommandRegistry.Execution run)
            {
                run.BeginCommit();
                Interlocked.Increment(ref calls);
                entered.SetResult();
                await release.Task.WaitAsync(timeout.Token);
            }
            const string file = "Storage/private-file";
            await using (var catalog = await MirrorPulseProductCatalog.OpenAsync(paths))
            await using (var registry = new BackgroundCommandRegistry(catalog))
            {
                var accepted = await registry.StartAsync(id, action, file, Change, timeout.Token);
                Assert.AreEqual(64, accepted.TargetId.Length);
                await entered.Task.WaitAsync(timeout.Token);
                try
                {
                    Assert.AreEqual("too-late", await registry.CancelAsync(id, timeout.Token));
                    await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
                        registry.StartAsync(id, action, "Storage/other", Change, timeout.Token));
                }
                finally { release.TrySetResult(); }
            }
            await using var reopened = await MirrorPulseProductCatalog.OpenAsync(paths);
            await reopened.InterruptBackgroundCommandsAsync(timeout.Token);
            await using var restarted = new BackgroundCommandRegistry(reopened);
            Assert.AreEqual("completed", (await restarted.StartAsync(id, action, file, Change, timeout.Token)).State);
            Assert.AreEqual(1, calls);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task TwoClientsShareOneOwnerAndCancellationReachesTheLiveStream()
    {
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        string root = Directory.CreateTempSubdirectory("mp-command-").FullName;
        try
        {
            var paths = new MirrorPulseStoragePaths(Path.Combine(root, "sync"), Path.Combine(root, "state"));
            var id = Guid.NewGuid();
            int calls = 0;
            var active = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task Scan(BackgroundCommandRegistry.Execution run)
            {
                Interlocked.Increment(ref calls);
                try
                {
                    await using var stream = new FileStream(Path.Combine(root, "partial"), FileMode.Create,
                        FileAccess.Write, FileShare.None, 4096, FileOptions.DeleteOnClose);
                    active.SetResult();
                    await Task.Delay(Timeout.Infinite, run.Token);
                }
                finally { closed.SetResult(); }
            }

            await using (var catalog = await MirrorPulseProductCatalog.OpenAsync(paths))
            await using (var registry = new BackgroundCommandRegistry(catalog))
            {
                var clients = Enumerable.Range(0, 8).Select(_ =>
                    registry.StartAsync(id, "sync.refresh", "normal", Scan, guard.Token));
                await Task.WhenAll(clients);
                await active.Task.WaitAsync(guard.Token);
                Assert.AreEqual(1, calls);
                await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
                    registry.StartAsync(id, "sync.refresh", "force", Scan, guard.Token));
                Assert.AreEqual("requested", await registry.CancelAsync(id, guard.Token));
                await closed.Task.WaitAsync(guard.Token);
                Assert.IsFalse(File.Exists(Path.Combine(root, "partial")));
            }
            await using var reopened = await MirrorPulseProductCatalog.OpenAsync(paths);
            await reopened.InterruptBackgroundCommandsAsync(guard.Token);
            await using var restarted = new BackgroundCommandRegistry(reopened);
            var result = await restarted.StartAsync(id, "sync.refresh", "normal", Scan, guard.Token);
            Assert.AreEqual("cancelled", result.State);
            Assert.AreEqual(1, calls);
            Assert.AreEqual(64, result.TargetId.Length);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    [DataRow("match", "completed")]
    [DataRow("missing", "interrupted")]
    [DataRow("changed", "interrupted")]
    public async Task InterruptedPublicationMustProveItsExactBytes(string scenario, string state)
    {
        string root = Directory.CreateTempSubdirectory("mp-publication-").FullName;
        try
        {
            var paths = new MirrorPulseStoragePaths(Path.Combine(root, "sync"), Path.Combine(root, "state"));
            Guid id = Guid.NewGuid();
            await using (var catalog = await MirrorPulseProductCatalog.OpenAsync(paths))
            {
                Assert.IsTrue(await catalog.AdmitBackgroundCommandAsync(id, "diagnostics.collect", new string('A', 64), default));
                await catalog.TransitionBackgroundCommandAsync(id, "accepted", "running");
                string destination = catalog.DiagnosticDestination(id);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                string temporary = destination + ".partial";
                await File.WriteAllTextAsync(temporary, "original");
                await catalog.PrepareDiagnosticPublicationAsync(id, temporary, default);
                if (scenario != "missing") File.Move(temporary, destination);
                if (scenario == "changed") await File.WriteAllTextAsync(destination, "replaced");
            }
            await using var reopened = await MirrorPulseProductCatalog.OpenAsync(paths);
            await reopened.InterruptBackgroundCommandsAsync(default);
            await reopened.InterruptBackgroundCommandsAsync(default);
            Assert.AreEqual(state, (await reopened.ReadUserCommandAsync(id))!.State);
            Assert.AreEqual(3, (await reopened.ReadOperationEventsAsync(id, 0)).Events.Count);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task CommitWinsAgainstLateCancelAndShutdownDrainsIt()
    {
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        string root = Directory.CreateTempSubdirectory("mp-commit-").FullName;
        try
        {
            var paths = new MirrorPulseStoragePaths(Path.Combine(root, "sync"), Path.Combine(root, "state"));
            await using var catalog = await MirrorPulseProductCatalog.OpenAsync(paths);
            var id = Guid.NewGuid();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using (var registry = new BackgroundCommandRegistry(catalog))
            {
                await registry.StartAsync(id, "diagnostics.collect", "snapshot", async run =>
                {
                    run.BeginCommit();
                    entered.SetResult();
                    await finish.Task.WaitAsync(guard.Token);
                    run.Token.ThrowIfCancellationRequested();
                });
                await entered.Task.WaitAsync(guard.Token);
                Assert.AreEqual("too-late", await registry.CancelAsync(id, guard.Token));
                finish.SetResult();
            }
            Assert.AreEqual("completed", (await catalog.ReadUserCommandAsync(id))!.State);
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
