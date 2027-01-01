using System.Security.Principal;
using CfSharp;
using MirrorPulse.Core.CloudFiles;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.Security;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp.Tests;

public sealed partial class MirrorPulseWindowsNamespacePermissionLeaseTests
{
    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles")]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SignedLocalNestedBirthSurvivesStartupScanEditAndRestart(bool mandatoryScan)
    {
        var package = Environment.GetEnvironmentVariable("MP_SIGNED_LOCAL_PACKAGE");
        if (Environment.GetEnvironmentVariable("MIRRORPULSE_NATIVE_TEST") != "1" || package is null)
            Assert.Inconclusive("Requires an isolated native environment with a signed Local package.");
        MirrorPulseNamespaceExecutionSessionTests.AssertExpectedArchitecture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var token = deadline.Token;
        string directory = Path.Combine(Path.GetTempPath(), "MirrorPulse-native-tests", Guid.NewGuid().ToString("N"));
        var paths = new MirrorPulseStoragePaths(Path.Combine(directory, "sync"), Path.Combine(directory, "data"));
        string cache = Path.Combine(paths.DataRootPath, "transfer-cache");
        string backend = Path.Combine(cache, "temporary", "configured-storage");
        Directory.CreateDirectory(backend);
        var topology = await MirrorPulseAtomicDirectoryJournalTests.PrepareDirectoryJournalTopologyAsync(paths, package, null, backend, cache, token);
        var root = topology.Roots.Single();
        var router = new MirrorPulseRootRouter(paths.SyncRootPath, [root]);
        var registry = new CfSharpMirrorPulseCloudRootRegistry();
        using var caller = WindowsIdentity.GetCurrent();
        string docs = Path.Combine(paths.SyncRootPath, "Docs");
        MirrorPulseCfSharpStateSession? session = null;
        registry.Register(new(paths.SyncRootPath, "0.1.0", Guid.NewGuid(), [1, 2, 3]));
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, ".mp-permission-fixture"), string.Empty, token);
            await using var catalog = await MirrorPulseProductCatalog.OpenAsync(paths, token);
            await catalog.SaveAdapterTopologyAsync(topology, token);
            await using var worker = new AdapterInstanceProcessSupervisor(catalog, new WindowsCredentialManagerStore());
            await worker.StartAsync(topology);
            while (!worker.IsConnected(root.InstanceId)) await Task.Delay(25, token);
            await using (var sdk = new MirrorPulseCloudFileSystemBuilder(paths).WithStateStore(new MirrorPulseCfSharpStateSession(paths))
                .WithContentProvider(new RemoteMovementContentGuard()).Build())
            {
                await sdk.StartAsync(token);
                (await sdk.Root.CreatePlaceholdersAsync(router.CreateRootPage().Children, cancellationToken: token)).ThrowIfAnyFailed();
                await sdk.GetDirectory("Docs").SetPopulationStateAsync(CloudDirectoryPopulationState.Complete, cancellationToken: token);
                SetProtectedFixtureUserOwner(sdk.Root, caller.User!);
                SetProtectedFixtureUserOwner(sdk.GetDirectory("Docs"), caller.User!);
            }
            const string file = "旅行/été/note.txt";
            for (int pass = 0; pass < 2; pass++)
            {
                await using var execution = new MirrorPulseNamespaceExecutionSession();
                await using var actor = new MirrorPulseNamespaceActor();
                await using var scheduler = new MirrorPulseInstanceScheduler();
                await using var work = new MirrorPulseNamespaceWorkAdmission([root.RootId]);
                var transport = new MirrorPulseNormalUserWorkerTransport(execution, worker, worker, worker, worker, worker);
                var provider = new MirrorPulseDemandProvider(router, transport, namespaceWork: work, catalog: catalog);
                CloudFileSystem? owner = null;
                var factory = new CfSharpMirrorPulseCloudRuntimeFactory(provider: provider, uploads: transport, stats: transport,
                    mutations: transport, router: router, catalog: catalog, mayDispatch: worker.IsConnected, scheduler: scheduler,
                    namespaceExecution: execution, namespaceActor: actor, namespaceWork: work, initializeNamespaceOnStart: true)
                {
                    TransferJournalOwnerReady = (fs, _) => owner = fs,
                    StateStoreDecorator = factory => session = (MirrorPulseCfSharpStateSession)factory
                };
                await using var runtime = factory.Create(paths);
                await runtime.StartAsync(token);
                if (pass == 0)
                {
                    void CreateTree()
                    {
                        Directory.CreateDirectory(Path.Combine(docs, "旅行", "été"));
                        File.WriteAllText(Path.Combine(docs, file), "original");
                    }
                    if (mandatoryScan)
                    {
                        // Keep dispatch out until the scan and the entire tree are both pending.
                        await scheduler.RunAsync(root.InstanceId, async stop =>
                        {
                            await catalog.BeginFullRescanAsync(stop);
                            CreateTree();
                            return true;
                        }, token);
                    }
                    else CreateTree();
                    await VerifyAsync("original");
                    File.WriteAllText(Path.Combine(docs, file), "edited");
                }
                await VerifyAsync("edited");
                Assert.AreEqual("edited", File.ReadAllText(Path.Combine(docs, file)));
                if (pass == 1 && mandatoryScan)
                {
                    Assert.IsNotNull(owner);
                    await VerifyShellBatchAsync(owner);
                }
            }

            async Task VerifyShellBatchAsync(CloudFileSystem owner)
            {
                // More than two dispatch batches, split across three directory depths.
                // The only native action is a pin change. Never read online content to
                // make a stuck hydration succeed.
                string[] folders = ["", "旅行/", "旅行/été/"];
                var names = Enumerable.Range(0, 18).Select(i => folders[i % folders.Length] + $"doc-{i}.bin").ToArray();
                foreach (string name in names)
                    await File.WriteAllTextAsync(Path.Combine(docs, name), name, token);
                for (int i = 0; i < 120 && names.Any(n => !File.Exists(Path.Combine(backend, n))); i++)
                    await Task.Delay(500, token);
                await VerifyAsync("edited");
                foreach (string name in names)
                    Assert.AreEqual(name, File.ReadAllText(Path.Combine(backend, name)));

                foreach (bool pin in new[] { false, true, false })
                {
                    foreach (string name in names)
                        await owner.GetFile("Docs/" + name).SetPinStateAsync(
                            pin ? CloudPinTarget.Pinned : CloudPinTarget.Unpinned, token);
                    var pending = names.ToHashSet();
                    for (int attempt = 0; attempt < 90 && pending.Count > 0; attempt++)
                    {
                        await Task.Delay(500, token);
                        foreach (string name in pending.ToArray())
                        {
                            var snapshot = await owner.GetFile("Docs/" + name).InspectAsync(token);
                            if (snapshot.SynchronizationState == CloudSynchronizationState.InSync &&
                                snapshot.PinState == (pin ? CloudPinState.Pinned : CloudPinState.Unpinned) &&
                                snapshot.ContentAvailability == (pin ? CloudContentAvailability.FullyAvailable : CloudContentAvailability.OnlineOnly))
                                pending.Remove(name);
                        }
                    }
                    foreach (string name in pending)
                    {
                        var snapshot = await owner.GetFile("Docs/" + name).InspectAsync(token);
                        TestContext.WriteLine($"{name}: {snapshot.PinState} {snapshot.ContentAvailability} {snapshot.SynchronizationState}");
                    }
                    Assert.AreEqual(0, pending.Count, $"Unsettled pin={pin}: {string.Join(", ", pending)}");
                    await VerifyAsync("edited");
                    foreach (string name in names)
                    {
                        Assert.AreEqual(name, File.ReadAllText(Path.Combine(backend, name)));
                        if (pin) Assert.AreEqual(name, File.ReadAllText(Path.Combine(docs, name)));
                    }
                }
            }

            async Task VerifyAsync(string expected)
            {
                Assert.IsNotNull(session);
                string target = Path.Combine(backend, file);
                int quiet = 0;
                for (int i = 0; i < 140; i++)
                {
                    await Task.Delay(250, token);
                    bool matches;
                    try { matches = File.Exists(target) && File.ReadAllText(target) == expected; }
                    catch (IOException ex) when ((ex.HResult & 0xffff) == 32) { matches = false; }
                    await using var tx = await session.OpenStore.BeginTransactionAsync(token);
                    var changes = await tx.Operations.ListAsync(1, token);
                    await tx.RollbackAsync(token);
                    quiet = matches && changes.Count == 0 && await catalog.ReadFullRescanAsync(token) is null ? quiet + 1 : 0;
                    if (quiet >= 3) return;
                }
                var scan = await catalog.ReadFullRescanAsync(token);
                var blocked = await catalog.ReadBlockedLocalOperationsAsync(token);
                await using var diagnostic = await session.OpenStore.BeginTransactionAsync(token);
                var remaining = await diagnostic.Operations.ListAsync(32, token);
                await diagnostic.RollbackAsync(token);
                Assert.Fail($"Nested file did not settle at {expected}. Remote exists={File.Exists(target)}, scan={scan is not null}, " +
                    $"blocked={string.Join(",", blocked.Select(b => $"{b.RelativePath}:{b.Reason}").Distinct())}, journal={string.Join(",", remaining.Select(r => $"{r.Sequence}:{r.Kind}:{r.ItemId}"))}");
            }
        }
        finally
        {
            registry.Unregister(paths.SyncRootPath);
            RestoreSourceContextFixtureForCleanup(directory, paths.SyncRootPath, caller.User!);
            // The x64 compatibility layer can briefly retain mapped runtime DLLs after
            // the Worker has exited. Retry cleanup only, after unregistering the test root.
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    DeleteFixture(directory);
                    break;
                }
                catch (Exception error) when (attempt < 6 && error is UnauthorizedAccessException or IOException)
                {
                    await Task.Delay(50 << attempt, CancellationToken.None);
                }
            }
        }
    }
}
