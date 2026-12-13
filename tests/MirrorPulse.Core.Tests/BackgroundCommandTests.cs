using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.State;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class BackgroundCommandTests
{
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
