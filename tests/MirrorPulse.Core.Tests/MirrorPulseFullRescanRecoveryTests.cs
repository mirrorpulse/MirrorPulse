using MirrorPulse.Core.CloudFiles;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class MirrorPulseFullRescanRecoveryTests
{
    private static string CreateTestRoot()
    {
        var workspace = Environment.GetEnvironmentVariable("MP_TEST_WORKSPACE") ?? Path.GetTempPath();
        return Directory.CreateDirectory(Path.Combine(workspace, "MirrorPulse-tests", Guid.NewGuid().ToString("N"))).FullName;
    }

    [TestMethod]
    public async Task RepeatedShutdownAfterAcknowledgementRediscoversChangesBeforeProjection()
    {
        string root = CreateTestRoot();
        var paths = new MirrorPulseStoragePaths(Path.Combine(root, "sync"), Path.Combine(root, "data"));
        Guid? generation = null;
        var discoveries = new List<string>();
        int projections = 0;
        try
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                await using var catalog = await MirrorPulseProductCatalog.OpenAsync(paths);
                using var stop = new CancellationTokenSource();
                string file = Path.Combine(root, "changed-between-attempts");
                await File.WriteAllTextAsync(file, $"edit-{attempt}");
                var recovery = new MirrorPulseFullRescanRecovery(catalog, async token =>
                {
                    discoveries.Add(await File.ReadAllTextAsync(file, token));
                    return 1;
                }, _ =>
                {
                    if (attempt < 3) stop.Cancel();
                    return ValueTask.CompletedTask;
                }, (id, _) =>
                {
                    Assert.AreEqual(generation, id);
                    projections++;
                    return ValueTask.CompletedTask;
                });
                if (attempt < 3)
                {
                    await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
                        recovery.RunAsync(new(attempt == 0), stop.Token).AsTask());
                    var checkpoint = await catalog.ReadFullRescanAsync();
                    Assert.IsNotNull(checkpoint);
                    generation ??= checkpoint.Generation;
                    Assert.AreEqual(generation, checkpoint.Generation);
                    Assert.AreEqual(MirrorPulseFullRescanPhase.Acknowledging, checkpoint.Phase);
                    Assert.AreEqual(0, projections);
                    continue;
                }
                await recovery.RunAsync(new(false), stop.Token);
                Assert.IsNull(await catalog.ReadFullRescanAsync());
            }
            Assert.AreEqual(1, projections);
            Assert.HasCount(4, discoveries);
            for (int index = 0; index < discoveries.Count; index++) Assert.AreEqual($"edit-{index}", discoveries[index]);
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task CancellationAtEndOfDiscoveryDoesNotBeginAcknowledgement()
    {
        using var stop = new CancellationTokenSource();
        var coordinator = new MirrorPulseFullRescanCoordinator(_ =>
        {
            stop.Cancel();
            return ValueTask.FromResult(1);
        }, _ => throw new AssertFailedException("Shutdown should leave discovery unacknowledged."));
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => coordinator.HandleAsync(new(true), stop.Token).AsTask());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InterruptedDiscoveryKeepsGenerationAndDeferredRootsAcrossRestart(bool cancelled)
    {
        string root = CreateTestRoot();
        var paths = new MirrorPulseStoragePaths(Path.Combine(root, "sync"), Path.Combine(root, "data"));
        RootId offline = new(Guid.NewGuid());
        Guid generation;
        int acknowledgements = 0;
        try
        {
            await using (var catalog = await MirrorPulseProductCatalog.OpenAsync(paths))
            {
                await catalog.RequireRootRescanAsync(offline);
                var recovery = new MirrorPulseFullRescanRecovery(catalog,
                    _ => cancelled ? throw new OperationCanceledException() : throw new UnauthorizedAccessException(),
                    _ => { acknowledgements++; return ValueTask.CompletedTask; }, (_, _) => ValueTask.CompletedTask);
                if (cancelled) await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => recovery.RunAsync(new(true)).AsTask());
                else await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => recovery.RunAsync(new(true)).AsTask());
                MirrorPulseFullRescanCheckpoint checkpoint = (await catalog.ReadFullRescanAsync())!;
                generation = checkpoint.Generation;
                Assert.AreEqual(MirrorPulseFullRescanPhase.Running, checkpoint.Phase);
                Assert.AreEqual(0, acknowledgements);
            }
            await using var reopened = await MirrorPulseProductCatalog.OpenAsync(paths);
            Assert.AreEqual(generation, (await reopened.BeginFullRescanAsync()).Generation);
            CollectionAssert.AreEqual(new[] { offline }, (await reopened.ReadDeferredRescanRootsAsync()).ToArray());
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => reopened.CompleteFullRescanAsync(Guid.NewGuid()));
            var resumed = new MirrorPulseFullRescanRecovery(reopened, _ => ValueTask.FromResult(1),
                _ => { acknowledgements++; return ValueTask.CompletedTask; }, (_, _) => ValueTask.CompletedTask);
            Assert.IsTrue((await resumed.RunAsync(new(false))).WasRequired);
            Assert.AreEqual(1, acknowledgements);
            Assert.IsNull(await reopened.ReadFullRescanAsync());
            // Completing the online scan cannot discard the offline root's obligation.
            CollectionAssert.AreEqual(new[] { offline }, (await reopened.ReadDeferredRescanRootsAsync()).ToArray());
            MirrorPulseRootRescanRequest request = (await reopened.ReadRootRescanRequestsAsync()).Single();
            Assert.IsTrue(await reopened.CompleteRootRescanAsync(offline, request.Generation));
            Assert.IsEmpty(await reopened.ReadDeferredRescanRootsAsync());
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task AckProjectionGapReplaysDiscoveryWithoutRepeatingRemoteWrite()
    {
        string root = CreateTestRoot();
        var paths = new MirrorPulseStoragePaths(Path.Combine(root, "sync"), Path.Combine(root, "data"));
        MirrorPulseMutationIntent intent = MirrorPulseMutationExecutorTests.Intent() with { Origin = MirrorPulseMutationOrigin.Rescan };
        int mutations = 0;
        int discoveries = 0;
        int acknowledgements = 0;
        try
        {
            async ValueTask<int> Scan(MirrorPulseProductCatalog catalog, CancellationToken token)
            {
                discoveries++;
                await new MirrorPulseMutationExecutor(catalog).ExecuteAsync(intent, async mutationToken =>
                {
                    mutations++;
                    await File.WriteAllTextAsync(Path.Combine(root, "remote"), "accepted", mutationToken);
                    return "accepted";
                }, (_, _) => ValueTask.CompletedTask, token);
                return 1;
            }
            await using (var catalog = await MirrorPulseProductCatalog.OpenAsync(paths))
            {
                var recovery = new MirrorPulseFullRescanRecovery(catalog, token => Scan(catalog, token),
                    _ => { acknowledgements++; return ValueTask.CompletedTask; }, (_, _) => throw new IOException("Projection unavailable."));
                await Assert.ThrowsExactlyAsync<IOException>(() => recovery.RunAsync(new(true)).AsTask());
                Assert.AreEqual(MirrorPulseFullRescanPhase.Acknowledging, (await catalog.ReadFullRescanAsync())!.Phase);
            }
            await using var reopened = await MirrorPulseProductCatalog.OpenAsync(paths);
            var resumed = new MirrorPulseFullRescanRecovery(reopened, token => Scan(reopened, token),
                _ => { acknowledgements++; return ValueTask.CompletedTask; }, (_, _) => ValueTask.CompletedTask);
            await resumed.RunAsync(new(false));
            Assert.AreEqual(2, discoveries);
            Assert.AreEqual(2, acknowledgements);
            Assert.AreEqual(1, mutations);
            Assert.AreEqual("accepted", await File.ReadAllTextAsync(Path.Combine(root, "remote")));
            Assert.IsNull(await reopened.ReadFullRescanAsync());
        }
        finally { Directory.Delete(root, true); }
    }
}
