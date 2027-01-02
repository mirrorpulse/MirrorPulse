using System.Diagnostics;
using System.Reflection;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using CfSharp;
using CfSharp.Native;
using MirrorPulse.CloudFiles.CfSharp;
using MirrorPulse.Core.CloudFiles;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp.Tests;

[TestClass]
[SupportedOSPlatform("windows10.0.19041")]
public sealed class MirrorPulseFullRescanPolicyTests
{
    [TestMethod]
    public async Task IndependentScansProgressWhileOneInstanceIsBusy()
    {
        InstanceId slow = InstanceId.New();
        InstanceId fast = InstanceId.New();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var scheduler = new MirrorPulseInstanceScheduler();
        int calls = 0;
        async ValueTask<int> ScanAsync(InstanceId id, CancellationToken token)
        {
            Interlocked.Increment(ref calls);
            return await scheduler.RunAsync<int>(id, async stop =>
            {
                if (id == slow) await release.Task.WaitAsync(stop);
                else release.TrySetResult();
                return id == slow ? 10 : 1;
            }, token);
        }
        int count = await MirrorPulseFullRescanPolicy.RunInstancesAsync([slow, slow, fast], ScanAsync, timeout.Token);
        Assert.AreEqual(11, count);
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    public async Task RepeatedInstanceScansBoundConcurrencyAndDoNotLoseWork()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var instances = Enumerable.Range(0, 64).Select(_ => InstanceId.New()).ToArray();
        int active = 0;
        for (int round = 0; round < 32; round++)
        {
            var seen = new System.Collections.Concurrent.ConcurrentDictionary<InstanceId, int>();
            int count = await MirrorPulseFullRescanPolicy.RunInstancesAsync(instances.Concat(instances.Reverse()),
                async (id, token) =>
                {
                    Assert.IsTrue(Interlocked.Increment(ref active) <= 2);
                    try
                    {
                        await Task.Yield();
                        token.ThrowIfCancellationRequested();
                        Assert.IsTrue(seen.TryAdd(id, 1));
                        return 1;
                    }
                    finally { Interlocked.Decrement(ref active); }
                }, timeout.Token);
            Assert.AreEqual(0, active);
            Assert.AreEqual(instances.Length, count);
            Assert.AreEqual(instances.Length, seen.Count);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InterruptedScansDrainAndNeverAcknowledgePartialDiscovery(bool cancel)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        InstanceId first = InstanceId.New();
        InstanceId second = InstanceId.New();
        await using var scheduler = new MirrorPulseInstanceScheduler();
        bool drained = false;
        bool acknowledged = false;
        ValueTask<int> ScanAsync(InstanceId id, CancellationToken token) =>
            scheduler.RunAsync<int>(id, async stop =>
            {
                if (id == first)
                {
                    started.TrySetResult();
                    try { await Task.Delay(Timeout.InfiniteTimeSpan, stop); }
                    finally { drained = true; }
                }
                await started.Task.WaitAsync(stop);
                if (!cancel) throw new IOException("Directory unavailable.");
                shutdown.Cancel();
                return 1;
            }, token);
        var coordinator = new MirrorPulseFullRescanCoordinator(
            token => MirrorPulseFullRescanPolicy.RunInstancesAsync([first, second], ScanAsync, token),
            _ => { acknowledged = true; return ValueTask.CompletedTask; });
        Task RunAsync() => coordinator.HandleAsync(new(true), shutdown.Token).AsTask();
        if (cancel) await Assert.ThrowsAsync<OperationCanceledException>(RunAsync);
        else await Assert.ThrowsAsync<IOException>(RunAsync);
        Assert.IsFalse(acknowledged);
        Assert.IsTrue(drained);
        Assert.AreEqual(1, await scheduler.RunAsync(first, _ => ValueTask.FromResult(1), timeout.Token));
        Assert.AreEqual(1, await scheduler.RunAsync(second, _ => ValueTask.FromResult(1), timeout.Token));
    }

    private static readonly string LoadedCfSharpVersion = typeof(CloudFileSystem).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(CloudFileSystem).Assembly.GetName().Version?.ToString() ?? "unknown";

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    public async Task NativeOverflowReconcilesFilesAndKeepsDisabledRootsOffline()
    {
        if (Environment.GetEnvironmentVariable("MIRRORPULSE_NATIVE_TEST") != "1")
            Assert.Inconclusive("Requires the disposable NativeCloudFiles verification environment.");
        string root = Path.Combine(Path.GetTempPath(), "MirrorPulse-native-tests", Guid.NewGuid().ToString("N"));
        var paths = new MirrorPulseStoragePaths(Path.Combine(root, "sync"), Path.Combine(root, "data"));
        var registry = new CfSharpMirrorPulseCloudRootRegistry();
        InstanceId active = InstanceId.New();
        InstanceId offline = InstanceId.New();
        RootRegistration Registration(InstanceId instance, string name, RootRegistrationState state) =>
            AdapterRootRegistrationMapper.Map(AdapterId.Parse("example.rescan"), instance,
                new AdapterRootDefinition(name, name, name, false), state);
        RootRegistration first = Registration(active, "Docs", RootRegistrationState.Active);
        RootRegistration second = Registration(offline, "Offline", RootRegistrationState.Disabled);
        var transport = new DiskWorker(Path.Combine(root, "remote"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            Directory.CreateDirectory(Path.Combine(paths.SyncRootPath, "Docs"));
            Directory.CreateDirectory(Path.Combine(paths.SyncRootPath, "Offline"));
            await File.WriteAllTextAsync(Path.Combine(paths.SyncRootPath, "Docs", "note.txt"), "active local data", timeout.Token);
            await File.WriteAllTextAsync(Path.Combine(paths.SyncRootPath, "Offline", "offline.txt"), "offline local data", timeout.Token);
            registry.Register(new(paths.SyncRootPath, "0.1.0", Guid.NewGuid(), [1, 2, 3]));
            var state = new MirrorPulseCfSharpStateSession(paths);
            await using var fileSystem = new MirrorPulseCloudFileSystemBuilder(paths).WithStateStore(state)
                .WithContentProvider(MirrorPulseDemandProvider.CreateWithoutAdapters(paths.SyncRootPath)).Build();
            await fileSystem.StartAsync(timeout.Token);
            await ReportCoordinationUsnsAsync(fileSystem, paths.SyncRootPath, timeout.Token);
            await using CloudLocalChangeFeed feed = fileSystem.CreateLocalChangeFeed(new() { BufferCapacity = 1 });
            await feed.StartAsync(timeout.Token);
            // Backpressure the official store while real native notifications fill the public feed buffer.
            await using (ICloudStateTransaction transaction = await state.OpenStore.BeginTransactionAsync(timeout.Token))
            {
                for (int index = 0; index < 128; index++)
                {
                    string path = Path.Combine(paths.SyncRootPath, "Docs", $"churn-{index}.txt");
                    File.WriteAllText(path, "overflow");
                    File.Delete(path);
                }
                await Task.Delay(500, timeout.Token);
                await transaction.RollbackAsync(timeout.Token);
            }
            CloudLocalChangeBatch signal;
            do
            {
                signal = await feed.ReadBatchAsync(timeout.Token);
                if (!signal.RequiresFullRescan) await feed.AcknowledgeAsync(signal.Changes.Select(change => change.OperationId), timeout.Token);
            } while (!signal.RequiresFullRescan);
            await using var catalog = await MirrorPulseProductCatalog.OpenAsync(paths, timeout.Token);
            var router = new MirrorPulseRootRouter(paths.SyncRootPath, [first, second]);
            var policy = new MirrorPulseFullRescanPolicy(fileSystem, feed, state, router, catalog, transport, transport,
                instance => instance == active, transport, transport, transport);
            try { await RetryRetainedConfirmationAsync(() => new MirrorPulseCfSharpFullRescanAdapter(feed, policy.ReconcileAsync).HandleAsync(signal, timeout.Token).AsTask(), catalog, timeout.Token); }
            catch (CloudFilesException exception)
            {
                Assert.Fail($"CfSharp {LoadedCfSharpVersion}: {exception.Operation}, HRESULT 0x{exception.HResult:X8}, Win32 {exception.Win32ErrorCode}; {exception}");
            }
            CollectionAssert.AreEqual(new[] { second.RootId }, (await catalog.ReadDeferredRescanRootsAsync(timeout.Token)).ToArray());
            Assert.AreEqual(1, transport.Uploads.GetValueOrDefault(active));
            Assert.AreEqual(0, transport.Uploads.GetValueOrDefault(offline));
            Assert.AreEqual("active local data", await File.ReadAllTextAsync(transport.PathFor(active, "note.txt"), timeout.Token));
            Assert.AreEqual(CloudSynchronizationState.InSync,
                (await fileSystem.GetFile("Docs/note.txt").InspectAsync(timeout.Token)).SynchronizationState);
            // A missing known file must not be deleted remotely if a different subtree is unreadable.
            File.Delete(Path.Combine(paths.SyncRootPath, "Docs", "note.txt"));
            string deniedPath = Path.Combine(paths.SyncRootPath, "Docs", "denied");
            DirectoryInfo denied = Directory.CreateDirectory(deniedPath);
            DirectorySecurity originalAcl = denied.GetAccessControl();
            var restricted = denied.GetAccessControl();
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            restricted.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.ListDirectory, AccessControlType.Deny));
            denied.SetAccessControl(restricted);
            try
            {
                var interrupted = new MirrorPulseFullRescanRecovery(catalog, policy.ReconcileAsync,
                    feed.AcknowledgeFullRescanAsync, (_, _) => ValueTask.CompletedTask);
                bool permissionFailed = false;
                try { await interrupted.RunAsync(new(true), timeout.Token); }
                catch (UnauthorizedAccessException) { permissionFailed = true; }
                catch (CloudFilesException exception) when (exception.Win32ErrorCode == 5) { permissionFailed = true; }
                Assert.IsTrue(permissionFailed, "The native fixture must exercise an actual denied directory.");
                Assert.AreEqual(0, transport.Deletes);
                Assert.IsTrue(File.Exists(transport.PathFor(active, "note.txt")));
                Assert.AreEqual(MirrorPulseFullRescanPhase.Running, (await catalog.ReadFullRescanAsync(timeout.Token))!.Phase);
            }
            finally { denied.SetAccessControl(originalAcl); Directory.Delete(deniedPath); }
            RootRegistration enabledSecond = Registration(offline, "Offline", RootRegistrationState.Active);
            policy = new(fileSystem, feed, state, new(paths.SyncRootPath, [first, enabledSecond]), catalog, transport, transport,
                _ => true, transport, transport, transport);
            var ackGap = new MirrorPulseFullRescanRecovery(catalog, policy.ReconcileAsync, feed.AcknowledgeFullRescanAsync,
                (_, _) => throw new IOException("Projection failed after native rescan acknowledgement."));
            await Assert.ThrowsExactlyAsync<IOException>(() => RetryRetainedConfirmationAsync(() => ackGap.RunAsync(new(false), timeout.Token).AsTask(), catalog, timeout.Token));
            Assert.AreEqual(MirrorPulseFullRescanPhase.Acknowledging, (await catalog.ReadFullRescanAsync(timeout.Token))!.Phase);
            Assert.AreEqual(1, transport.Uploads[active]);
            Assert.AreEqual(1, transport.Uploads[offline]);
            Assert.AreEqual("offline local data", await File.ReadAllTextAsync(transport.PathFor(offline, "offline.txt"), timeout.Token));
            Assert.AreEqual(0, transport.Deletes);
            Assert.AreEqual("active local data", await File.ReadAllTextAsync(transport.PathFor(active, "note.txt"), timeout.Token));
            var heldReview = (await catalog.ReadBlockedLocalOperationsAsync(timeout.Token)).Single(row =>
                row.Reason == MirrorPulseLocalOperationBlockReason.LocalDeletionReviewRequired && row.RelativePath == "Docs/note.txt");
            await feed.DisposeAsync();
            await fileSystem.DisposeAsync();
            await catalog.DisposeAsync();
            var restartedState = new MirrorPulseCfSharpStateSession(paths);
            await using var restarted = new MirrorPulseCloudFileSystemBuilder(paths).WithStateStore(restartedState)
                .WithContentProvider(MirrorPulseDemandProvider.CreateWithoutAdapters(paths.SyncRootPath)).Build();
            await restarted.StartAsync(timeout.Token);
            await using CloudLocalChangeFeed restartedFeed = restarted.CreateLocalChangeFeed();
            await restartedFeed.StartAsync(timeout.Token);
            await using var reopenedCatalog = await MirrorPulseProductCatalog.OpenAsync(paths, timeout.Token);
            policy = new(restarted, restartedFeed, restartedState, new(paths.SyncRootPath, [first, enabledSecond]), reopenedCatalog,
                transport, transport, _ => true, transport, transport, transport);
            var recovered = new MirrorPulseFullRescanRecovery(reopenedCatalog, policy.ReconcileAsync, restartedFeed.AcknowledgeFullRescanAsync,
                async (generation, token) =>
                {
                    MirrorPulseRootRescanRequest request = (await reopenedCatalog.ReadCapturedRootRescanRequestsAsync(generation, token)).Single();
                    Assert.AreEqual(second.RootId, request.RootId);
                    Assert.IsTrue(await reopenedCatalog.CompleteRootRescanAsync(request.RootId, request.Generation, token));
                });
            Assert.IsTrue((await recovered.RunAsync(new(false), timeout.Token)).WasRequired);
            Assert.IsNull(await reopenedCatalog.ReadFullRescanAsync(timeout.Token));
            Assert.IsEmpty(await reopenedCatalog.ReadDeferredRescanRootsAsync(timeout.Token));
            Assert.AreEqual(1, transport.Uploads[active]);
            Assert.AreEqual(1, transport.Uploads[offline]);
            Assert.AreEqual(0, transport.Deletes);
            Assert.AreEqual("active local data", await File.ReadAllTextAsync(transport.PathFor(active, "note.txt"), timeout.Token));
            var reopenedReview = (await reopenedCatalog.ReadBlockedLocalOperationsAsync(timeout.Token)).Single(row =>
                row.Reason == MirrorPulseLocalOperationBlockReason.LocalDeletionReviewRequired && row.RelativePath == "Docs/note.txt");
            Assert.AreEqual(heldReview, reopenedReview);
            await File.WriteAllTextAsync(Path.Combine(paths.SyncRootPath, "Docs", "after.txt"), "after rescan", timeout.Token);
            Assert.IsFalse((await restartedFeed.ReadBatchAsync(timeout.Token)).RequiresFullRescan);
            await using var admission = new MirrorPulseNamespaceWorkAdmission([first.RootId, second.RootId]);
            // This content-policy fixture has no strict namespace membership. Inspect its
            // real root bindings before opening test work admission; no Host readiness is claimed.
            await using (var initialAdmission = await admission.BeginRecoveryAsync([first.RootId, second.RootId], timeout.Token))
            {
                foreach (string rootPath in new[] { "Docs", "Offline" })
                {
                    var actual = await restarted.GetDirectory(rootPath).InspectAsync(timeout.Token);
                    Assert.IsTrue(actual.Exists); Assert.AreEqual(CloudItemKind.Directory, actual.Kind); Assert.IsNotNull(actual.LocalBinding);
                }
                initialAdmission.CompleteAfterFreshAudit();
            }
            await using var heldRoot = await admission.BeginRecoveryAsync([first.RootId], timeout.Token);
            await File.WriteAllTextAsync(Path.Combine(paths.SyncRootPath, "Docs", "gated.txt"), "closed root bytes", timeout.Token);
            await File.WriteAllTextAsync(Path.Combine(paths.SyncRootPath, "Offline", "continued.txt"), "admitted root bytes", timeout.Token);
            var admittedPolicy = new MirrorPulseFullRescanPolicy(restarted, restartedFeed, restartedState,
                new(paths.SyncRootPath, [first, enabledSecond]), reopenedCatalog, transport, transport,
                _ => true, transport, transport, transport, namespaceWork: admission);
            await RetryRetainedConfirmationAsync(() => admittedPolicy.ReconcileAsync(timeout.Token).AsTask(), reopenedCatalog, timeout.Token);
            Assert.AreEqual(1, transport.Uploads[active]); Assert.AreEqual(2, transport.Uploads[offline]);
            Assert.IsFalse(File.Exists(transport.PathFor(active, "gated.txt")));
            Assert.AreEqual("admitted root bytes", await File.ReadAllTextAsync(transport.PathFor(offline, "continued.txt"), timeout.Token));
            Assert.AreEqual("closed root bytes", await File.ReadAllTextAsync(Path.Combine(paths.SyncRootPath, "Docs", "gated.txt"), timeout.Token));
            CollectionAssert.AreEqual(new[] { first.RootId }, (await reopenedCatalog.ReadDeferredRescanRootsAsync(timeout.Token)).ToArray());
            Assert.IsFalse(admission.IsAdmitted(first.RootId));
            TestContext.WriteLine("RescanWorkAdmission: currentNativeBindings=True; closedRootDeferred=True; closedRootBytesPreserved=True; otherRootActuallyUploaded=True; stableRootIds=True; completeOriginalAclAndRestartAssertionsRetained=True; strictHostReady=False.");
        }
        finally
        {
            registry.Unregister(paths.SyncRootPath);
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    public async Task NativeFullRescanPreservesARetiredPathAndItsSuccessor()
    {
        if (Environment.GetEnvironmentVariable("MIRRORPULSE_NATIVE_TEST") != "1")
            Assert.Inconclusive("Requires the disposable NativeCloudFiles verification environment.");
        string directory = Path.Combine(Path.GetTempPath(), "MirrorPulse-native-tests", Guid.NewGuid().ToString("N"));
        var paths = new MirrorPulseStoragePaths(Path.Combine(directory, "sync"), Path.Combine(directory, "data"));
        var registry = new CfSharpMirrorPulseCloudRootRegistry();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        try
        {
            registry.Register(new(paths.SyncRootPath, "0.1.0", Guid.NewGuid(), [1, 2, 3]));
            var state = new MirrorPulseCfSharpStateSession(paths);
            await using var fileSystem = new MirrorPulseCloudFileSystemBuilder(paths).WithStateStore(state)
                .WithContentProvider(MirrorPulseDemandProvider.CreateWithoutAdapters(paths.SyncRootPath)).Build();
            await fileSystem.StartAsync(token);
            await using var feed = fileSystem.CreateLocalChangeFeed();
            await using var catalog = await MirrorPulseProductCatalog.OpenAsync(paths, token);
            var transport = new DiskWorker(Path.Combine(directory, "remote"));
            await VerifyRetiredPathSuccessorAsync(fileSystem, feed, state, catalog, paths, transport, token);
            TestContext.WriteLine("RescanRetiredGenerations: actualSourceDelete=True; actualOriginalSdkAck=True; " +
                "duplicateDeletePrevented=True; laterBackendBytesPreserved=True; originalSdkTombstoneUnchanged=True; " +
                "newPhysicalObjectAcceptedWithoutHistoricalBaseline=True.");
        }
        finally
        {
            registry.Unregister(paths.SyncRootPath);
            Directory.Delete(directory, true);
        }
    }

    private async Task RetryRetainedConfirmationAsync(Func<Task> operation, MirrorPulseProductCatalog catalog, CancellationToken token)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { await operation(); return; }
            catch (MirrorPulseMutationAmbiguousException) when (attempt < 4)
            {
                MirrorPulseMutationRecord[] retained = (await catalog.ReadIncompleteMutationsAsync(token))
                    .Where(record => record.State == MirrorPulseMutationState.RemoteAccepted).ToArray();
                if (retained.Length == 0) throw;
                foreach (MirrorPulseMutationRecord record in retained)
                {
                    Assert.IsNotNull(await catalog.ReadContentAcceptanceProofAsync(record.Intent.OperationId, token));
                    MirrorPulseContentConfirmationReceipt? receipt = await catalog.ReadContentConfirmationReceiptAsync(record.Intent.OperationId, token);
                    if (receipt is null) throw;
                    ReportConfirmation(receipt, attempt);
                    if (receipt.Outcome is not (MirrorPulseContentConfirmationOutcome.Busy or
                        MirrorPulseContentConfirmationOutcome.ProtectionLost or MirrorPulseContentConfirmationOutcome.NativeAppliedProjectionPending)) throw;
                    Assert.IsFalse(receipt.MayAcknowledge);
                }
                await Task.Delay(50, token);
            }
            catch (Exception exception)
            {
                // Only disposable fixture paths and data exist in this native test.
                TestContext.WriteLine($"Rescan acceptance failure: {exception}");
                foreach (var record in await catalog.ReadIncompleteMutationsAsync(token))
                {
                    if (record.State != MirrorPulseMutationState.RemoteAccepted) continue;
                    if (await catalog.ReadContentConfirmationReceiptAsync(record.Intent.OperationId, token) is { } receipt)
                        ReportConfirmation(receipt, attempt);
                }
                throw;
            }
        }
    }

    private void ReportConfirmation(MirrorPulseContentConfirmationReceipt receipt, int attempt) =>
        TestContext.WriteLine($"Rescan confirmation recovery: attempt={attempt}, outcome={receipt.Outcome}, " +
            $"stage={receipt.Stage}, nativeStage={receipt.NativeStage}, prepared={receipt.NativeIdentityPrepared}, " +
            $"nativeApplied={receipt.NativeApplied}, verified={receipt.NativeConfirmationVerified}, projected={receipt.DurableProjectionCommitted}, " +
            $"prepareHResult={receipt.PreparationHResult:X8}, markHResult={receipt.NativeMarkHResult:X8}, " +
            $"nativeError={receipt.NativeErrorHResult:X8}, projectionError={receipt.ProjectionErrorHResult:X8}, " +
            $"bytesVerified={receipt.BytesVerified}, segmentsRead={receipt.SegmentsRead}, observedInSync={receipt.ObservedInSync}.");

    private async Task VerifyRetiredPathSuccessorAsync(CloudFileSystem fileSystem, CloudLocalChangeFeed feed,
        MirrorPulseCfSharpStateSession state, MirrorPulseProductCatalog catalog, MirrorPulseStoragePaths paths,
        DiskWorker transport, CancellationToken token)
    {
        InstanceId instance = InstanceId.New();
        RootRegistration root = AdapterRootRegistrationMapper.Map(AdapterId.Parse("example.rescan"), instance,
            new AdapterRootDefinition("Generations", "Generations", "Generations", false), RootRegistrationState.Active);
        Directory.CreateDirectory(Path.Combine(paths.SyncRootPath, "Generations"));
        var router = new MirrorPulseRootRouter(paths.SyncRootPath, [root]);
        var completion = new MirrorPulseJournalUploadCompletion(feed, state, new(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1)));
        string oldRemote = transport.PathFor(instance, "retired.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(oldRemote)!);
        await File.WriteAllBytesAsync(oldRemote, [], token);
        string revision = Convert.ToHexString(SHA256.HashData(Array.Empty<byte>()));
        var acknowledged = new CloudPlaceholderIdentity(Guid.NewGuid(), "acknowledged-generation", revision);
        await fileSystem.GetDirectory("Generations").CreatePlaceholdersAsync([
            CloudFilePlaceholderSpec.CreateBuilder("retired.txt", acknowledged, 0).WithInSyncState(true).Build()], cancellationToken: token);
        await feed.StartAsync(token);
        long after = (await feed.BeginScanAsync(token)).ThroughSequence;
        File.Delete(Path.Combine(paths.SyncRootPath, "Generations", "retired.txt"));
        MirrorPulseWorkerChangeCommand? deletion = null;
        int attempts = 0;
        while (deletion is null)
        {
            var scan = await feed.BeginScanAsync(token);
            var observed = new List<string>();
            while (true)
            {
                var page = await feed.ReadPageAsync(scan, after, 256, token);
                Assert.IsFalse(page.RequiresFullRescan, "The isolated Delete journal fixture requires a complete public scan.");
                foreach (var change in page.Changes.Where(change => change.RelativePath.Replace('\\', '/') == "Generations/retired.txt"))
                {
                    observed.Add($"{change.Kind}/{change.ItemId}");
                    if (change.Kind == CloudLocalChangeKind.Delete)
                        deletion = new(change.OperationId, change.Sequence, instance, root.UniquenessKey, MirrorPulseWorkerChangeKind.Delete,
                            "retired.txt", null, null, false, change.ItemId, change.ObservedAt);
                }
                after = page.LastScannedSequence;
                if (!page.HasMore) break;
            }
            if (++attempts > 200)
                Assert.Fail($"The public feed has no real original Delete: fullRescan={scan.RequiresFullRescan}, observed={string.Join(',', observed)}.");
            if (deletion is null) await Task.Delay(20, token);
        }
        Assert.AreEqual(acknowledged.ItemId, deletion.ItemId, "The real original Delete must identify the exact retired object.");
        var deletionIntent = new MirrorPulseMutationIntent(deletion.OperationId, instance, root.UniquenessKey,
            deletion.Kind, deletion.RelativePath, null, false, revision, null, null, MirrorPulseMutationOrigin.Journal)
        { JournalItemId = deletion.ItemId };
        await new MirrorPulseMutationExecutor(catalog).ExecuteAsync(deletionIntent,
            stop => transport.DeleteAsync(new(instance, deletion.RelativePath, revision, false, deletion.OperationId, root.UniquenessKey), stop),
            (_, stop) => completion.AcknowledgeSuccessfulUploadAsync(deletion.OperationId, null, stop), token);
        CloudItemState tombstone;
        await using (var transaction = await state.OpenStore.BeginTransactionAsync(token))
        {
            tombstone = (await transaction.Items.GetByItemIdAsync(acknowledged.ItemId, token))!;
            Assert.IsTrue(tombstone.IsTombstone);
            Assert.IsNull(await transaction.Operations.GetAsync(deletion.OperationId, token), "The original public ACK must really commit.");
            await transaction.RollbackAsync(token);
        }
        int completedDeletes = transport.Deletes;
        var policy = new MirrorPulseFullRescanPolicy(fileSystem, feed, state, router, catalog,
            transport, transport, _ => true, transport, transport, transport);
        await RetryRetainedConfirmationAsync(() => policy.ReconcileAsync(token).AsTask(), catalog, token);
        Assert.AreEqual(completedDeletes, transport.Deletes, "An exact source-accepted and SDK-acknowledged deletion must not run twice.");
        await File.WriteAllTextAsync(oldRemote, "later independent bytes", token);
        await RetryRetainedConfirmationAsync(() => policy.ReconcileAsync(token).AsTask(), catalog, token);
        Assert.AreEqual("later independent bytes", await File.ReadAllTextAsync(oldRemote, token));
        Assert.AreEqual(completedDeletes, transport.Deletes);
        await using (var transaction = await state.OpenStore.BeginTransactionAsync(token))
        {
            Assert.AreEqual(JsonSerializer.Serialize(tombstone),
                JsonSerializer.Serialize(await transaction.Items.GetByItemIdAsync(acknowledged.ItemId, token)));
            await transaction.RollbackAsync(token);
        }
        var retired = new CloudPlaceholderIdentity(Guid.NewGuid(), "old-generation", "old-v1");
        await fileSystem.GetDirectory("Generations").CreatePlaceholdersAsync([
            CloudFilePlaceholderSpec.CreateBuilder("same.txt", retired, 0).WithInSyncState(true).Build()], cancellationToken: token);
        CloudFile file = fileSystem.GetFile("Generations/same.txt");
        var original = await file.InspectAsync(token);
        await file.DeleteAsync(token);
        await File.WriteAllTextAsync(file.FullPath, "new generation bytes", token);
        file = fileSystem.GetFile("Generations/same.txt");
        var successor = await file.InspectAsync(token);
        Assert.IsTrue(successor.Exists); Assert.IsFalse(successor.IsPlaceholder);
        Assert.AreNotEqual(original.LocalBinding, successor.LocalBinding);
        int originalDeletes = transport.Deletes;
        await RetryRetainedConfirmationAsync(() => policy.ReconcileAsync(token).AsTask(), catalog, token);
        Assert.AreEqual(1, transport.Uploads.GetValueOrDefault(instance), "A new generation cannot borrow a retired source revision.");
        Assert.AreEqual(originalDeletes, transport.Deletes);
        Assert.AreEqual("new generation bytes", await File.ReadAllTextAsync(transport.PathFor(instance, "same.txt"), token));
        var accepted = await file.InspectAsync(token);
        Assert.AreEqual(successor.LocalBinding, accepted.LocalBinding);
        Assert.AreNotEqual(retired.ItemId, CloudPlaceholderIdentity.Decode(accepted.PlaceholderIdentity.Span).ItemId);
        Assert.AreEqual(CloudSynchronizationState.InSync, accepted.SynchronizationState);
        Assert.IsEmpty((await catalog.ReadIncompleteMutationsAsync(token)).Where(record => record.Intent.InstanceId == instance));
    }

    private async Task ReportCoordinationUsnsAsync(CloudFileSystem fileSystem, string syncRoot, CancellationToken token)
    {
        // Isolate the library calls from all product scanning and Worker code. This unique
        // disposable fixture is the only place where an unconditional in-sync call is made.
        const string name = "coordination-probe.txt";
        await File.WriteAllTextAsync(Path.Combine(syncRoot, name), "coordination probe", token);
        CloudFile file = fileSystem.GetFile(name);
        var identity = new CloudPlaceholderIdentity(Guid.NewGuid(), "probe", "probe-revision");
        CloudPlaceholderMutationResult converted = await file.ConvertToPlaceholderAsync(identity, cancellationToken: token);
        CloudStateChangeResult cleared = await file.SetInSyncAsync(false, cancellationToken: token);
        CloudStateChangeResult marked = await file.SetInSyncAsync(true, cancellationToken: token);
        CloudStateChangeResult changed = await file.SetInSyncAsync(false, cancellationToken: token);
        CloudPlaceholderMutationResult patched = await file.UpdatePlaceholderAsync(CloudPlaceholderPatch.CreateBuilder()
            .WithMetadata(CloudPlaceholderMetadata.CreateFileBuilder().WithLastWriteTime(DateTimeOffset.UtcNow.AddMinutes(-1)).Build())
            .WithInSyncState(false).Build(), token);
        TestContext.WriteLine($"CfSharp {LoadedCfSharpVersion} coordination USNs: convert={converted.OperationUsn}, clear={cleared.OperationUsn}, mark={marked.OperationUsn}, changed={changed.OperationUsn}, metadata={patched.OperationUsn}; OS={Environment.OSVersion.Version}.");
        string path = Path.Combine(syncRoot, name);
        var native = SetNativeOutOfSync(path);
        TestContext.WriteLine($"CfSharp.Native direct coordination: HRESULT=0x{native.HResult:X8}, USN={native.Usn}.");
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "fsutil.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in new[] { "usn", "readdata", path }) start.ArgumentList.Add(argument);
        using Process process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync(token);
        Task<string> error = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        Match match = Regex.Match(await output, @"(?im)^\s*USN\s*:\s*(0x[0-9a-f]+)");
        await error;
        TestContext.WriteLine($"Windows file USN query: exit={process.ExitCode}, USN={(match.Success ? match.Groups[1].Value : "unavailable")}.");
        Assert.AreEqual("coordination probe", await File.ReadAllTextAsync(path, token));
        await file.DeleteAsync(token);
    }

    private static unsafe (int HResult, long Usn) SetNativeOutOfSync(string path)
    {
        // Diagnostic only: use the library's public native declaration against a standard
        // handle to this disposable fixture, without adding a product fallback.
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        long usn = 0;
        int result = CfApi.CfSetInSyncState(handle.DangerousGetHandle(), CfInSyncState.NotInSync, CfSetInSyncFlags.None, &usn);
        return (result, usn);
    }

    internal sealed class DiskWorker(string root) : IMirrorPulseWorkerUploadTransport, IMirrorPulseWorkerStatTransport,
        IMirrorPulseWorkerRangeTransport, IMirrorPulseWorkerDirectoryPageSource, IMirrorPulseWorkerMutationTransport
    {
        internal System.Collections.Concurrent.ConcurrentQueue<(string Name, Guid? Operation, string Hash)> Writes { get; } = new();
        public Dictionary<InstanceId, int> Uploads { get; } = [];
        public int Deletes { get; private set; }
        public string PathFor(InstanceId instance, string path) => Path.Combine(root, instance.ToString(), path.Replace('/', Path.DirectorySeparatorChar));
        private string? Revision(InstanceId instance, string path) => File.Exists(PathFor(instance, path))
            ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(PathFor(instance, path)))) :
            Directory.Exists(PathFor(instance, path)) ? "directory:" + path.Replace('\\', '/') : null;
        public ValueTask<string> CreateDirectoryAsync(MirrorPulseWorkerCreateDirectoryRequest request, CancellationToken cancellationToken)
        {
            string? actual = Revision(request.InstanceId, request.NormalizedPath);
            if (actual is not null) throw new MirrorPulseWorkerMutationConflictException(null, actual);
            Directory.CreateDirectory(PathFor(request.InstanceId, request.NormalizedPath));
            return ValueTask.FromResult(Revision(request.InstanceId, request.NormalizedPath)!);
        }
        public ValueTask<string?> StatAsync(MirrorPulseWorkerStatRequest request, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Revision(request.InstanceId, request.NormalizedPath));
        public async ValueTask<string> UploadAsync(MirrorPulseWorkerUploadRequest request, CancellationToken cancellationToken)
        {
            string? actual = Revision(request.InstanceId, request.NormalizedPath);
            if (actual != request.ExpectedRevision) throw new MirrorPulseWorkerMutationConflictException(request.ExpectedRevision, actual);
            string path = PathFor(request.InstanceId, request.NormalizedPath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using (var target = File.Create(path)) await request.Content.CopyToAsync(target, cancellationToken);
            Uploads[request.InstanceId] = Uploads.GetValueOrDefault(request.InstanceId) + 1;
            string digest = Revision(request.InstanceId, request.NormalizedPath)!;
            Writes.Enqueue((request.NormalizedPath, request.OperationId, digest));
            return digest;
        }
        public ValueTask<MirrorPulseWorkerDirectoryPage> ReadDirectoryPageAsync(MirrorPulseWorkerDirectoryPageRequest request, CancellationToken cancellationToken)
        {
            string path = PathFor(request.InstanceId, request.NormalizedPath);
            MirrorPulseWorkerDirectoryEntry[] entries = Directory.Exists(path) ? Directory.GetFileSystemEntries(path).Select(file =>
            {
                string relative = Path.GetRelativePath(PathFor(request.InstanceId, string.Empty), file).Replace('\\', '/');
                return new MirrorPulseWorkerDirectoryEntry("remote:" + relative, Revision(request.InstanceId, relative)!, Directory.Exists(file) ? "Directory" : "File", relative,
                    Directory.Exists(file) ? 0 : new FileInfo(file).Length, null, null, false);
            }).ToArray() : [];
            return ValueTask.FromResult(new MirrorPulseWorkerDirectoryPage(entries, ReadOnlyMemory<byte>.Empty, true));
        }
        public ValueTask<Stream> ReadRangeAsync(MirrorPulseWorkerReadRangeRequest request, CancellationToken cancellationToken) =>
            ValueTask.FromResult<Stream>(new MemoryStream(File.ReadAllBytes(PathFor(request.InstanceId, request.NormalizedPath))
                .AsSpan((int)request.Offset, (int)request.Length).ToArray()));
        public ValueTask<string?> DeleteAsync(MirrorPulseWorkerDeleteRequest request, CancellationToken cancellationToken)
        {
            string? actual = Revision(request.InstanceId, request.NormalizedPath);
            if (actual is not null && actual != request.ExpectedRevision) throw new MirrorPulseWorkerMutationConflictException(request.ExpectedRevision, actual);
            Deletes++;
            File.Delete(PathFor(request.InstanceId, request.NormalizedPath));
            return ValueTask.FromResult<string?>(null);
        }
        public ValueTask<string> MoveAsync(MirrorPulseWorkerMoveRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
