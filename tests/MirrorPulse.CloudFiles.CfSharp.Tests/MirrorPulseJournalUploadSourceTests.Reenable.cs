using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using CfSharp;
using MirrorPulse.Core.CloudFiles;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp.Tests;

public sealed partial class MirrorPulseJournalUploadSourceTests
{
    private enum ReenableRemoteChange { None, Edit, Move }

    [TestMethod]
    public async Task ReenableTransportSupportsProductionAcceptedUploadReadback()
    {
        var instance = InstanceId.New(); var remote = new ReenableTransport(instance);
        byte[] bytes = "accepted baseline"u8.ToArray();
        Guid operation = Guid.NewGuid(); string hash = Convert.ToHexString(SHA256.HashData(bytes));
        var intent = new MirrorPulseMutationIntent(operation, instance, "docs", MirrorPulseWorkerChangeKind.Create,
            "reenabled.txt", null, false, null, bytes.LongLength, hash, MirrorPulseMutationOrigin.Journal);
        var readback = new MirrorPulseMutationReadback(remote, remote, remote);
        Assert.IsNull(await readback.ReadMetadataAsync(intent, default));
        using var content = new MemoryStream(bytes);
        string revision = await remote.UploadAsync(new(instance, intent.RelativePath, null, content,
            bytes.LongLength, operation, hash, "docs"), default);
        var metadata = await readback.ReadMetadataAsync(intent, default);
        Assert.IsNotNull(metadata); Assert.AreEqual("reenable:file", metadata.RemoteId);
        Assert.AreEqual(bytes.LongLength, metadata.Length); Assert.AreEqual(revision, metadata.RemoteRevision);
        var accepted = new MirrorPulseMutationRecord(intent, MirrorPulseMutationState.RemoteAccepted, revision, DateTimeOffset.UtcNow);
        var proof = await readback.VerifyAsync(accepted, default);
        Assert.AreEqual(MirrorPulseMutationProofKind.Verified, proof.Kind); Assert.AreEqual(revision, proof.Revision);
        Assert.HasCount(1, remote.Uploads);
        remote.Seed("concurrent remote edit"u8.ToArray());
        Assert.AreEqual(MirrorPulseMutationProofKind.Conflict, (await readback.VerifyAsync(accepted, default)).Kind);
        Assert.HasCount(1, remote.Uploads);
    }

    [TestMethod]
    public async Task ReenableQuietObservationUsesOfficialJournalQueriesWithoutWaitingForANotification()
    {
        string directory = Path.Combine(Path.GetTempPath(), "MirrorPulse-tests", Guid.NewGuid().ToString("N"));
        var paths = new MirrorPulseStoragePaths(Path.Combine(directory, "sync"), Path.Combine(directory, "data"));
        Guid original = Guid.NewGuid(), item = Guid.NewGuid(), unrelated = Guid.NewGuid();
        // This checks repository semantics, not storage latency under concurrent CI load.
        CancellationToken observationToken = TestContext.CancellationToken;
        try
        {
            Directory.CreateDirectory(paths.SyncRootPath);
            await using var store = await MirrorPulseCfSharpStateStoreFactory.Create(paths).OpenAsync(new(paths.SyncRootPath), observationToken);
            Assert.IsFalse(await ReenableJournalContainsAsync(store, [original], [item], observationToken));
            await using (var transaction = await store.BeginTransactionAsync(observationToken))
            {
                await transaction.Operations.EnqueueAsync(new(original, CloudStateOperationKind.MetadataUpdate, null, [1], DateTimeOffset.UtcNow, 0, null, 0), observationToken);
                await transaction.Operations.EnqueueAsync(new(unrelated, CloudStateOperationKind.MetadataUpdate, null, [1], DateTimeOffset.UtcNow, 0, null, 0), observationToken);
                await transaction.CommitAsync(observationToken);
            }
            Assert.IsTrue(await ReenableJournalContainsAsync(store, [original], [item], observationToken));
            await using (var transaction = await store.BeginTransactionAsync(observationToken))
            {
                await transaction.Operations.RemoveAsync(original, observationToken); await transaction.CommitAsync(observationToken);
            }
            Assert.IsFalse(await ReenableJournalContainsAsync(store, [original], [item], observationToken));
            await using (var transaction = await store.BeginTransactionAsync(observationToken))
            {
                await transaction.Items.UpsertAsync(new(item, "source:item", "Docs/reenabled.txt", CloudItemKind.File, "base", 42, false, DateTimeOffset.UtcNow), observationToken);
                await transaction.Operations.EnqueueAsync(new(Guid.NewGuid(), CloudStateOperationKind.ContentUpdate, item, [1], DateTimeOffset.UtcNow, 0, null, 0), observationToken);
                await transaction.CommitAsync(observationToken);
            }
            Assert.IsTrue(await ReenableJournalContainsAsync(store, [original], [item], observationToken));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    [SupportedOSPlatform("windows10.0.26100")]
    public Task NativeReenabledRootUploadsOfflineEditsAgainstItsRetainedBaselineAfterRestart() =>
        RunReenabledRootScenarioAsync(ReenableRemoteChange.None);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    [SupportedOSPlatform("windows10.0.26100")]
    public Task NativeReenabledRootPreservesOfflineEditsAndAllOriginalsWhenRemoteChangedAfterRestart() =>
        RunReenabledRootScenarioAsync(ReenableRemoteChange.Edit);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    [SupportedOSPlatform("windows10.0.26100")]
    public Task NativeReenabledRootPreservesOfflineEditsWhenTheOriginalRemoteAddressWasMoved() =>
        RunReenabledRootScenarioAsync(ReenableRemoteChange.Move);

    [SupportedOSPlatform("windows10.0.26100")]
    private async Task RunReenabledRootScenarioAsync(ReenableRemoteChange remoteChange)
    {
        if (Environment.GetEnvironmentVariable("MIRRORPULSE_NATIVE_TEST") != "1")
            Assert.Inconclusive("Requires the disposable NativeCloudFiles verification environment.");
        MirrorPulseNamespaceExecutionSessionTests.AssertExpectedArchitecture();
        string directory = Path.Combine(Path.GetTempPath(), "MirrorPulse-native-tests", Guid.NewGuid().ToString("N"));
        var paths = new MirrorPulseStoragePaths(Path.Combine(directory, "sync"), Path.Combine(directory, "data"));
        var registry = new CfSharpMirrorPulseCloudRootRegistry();
        InstanceId instance = InstanceId.New();
        var root = AdapterRootRegistrationMapper.Map(AdapterId.Parse("example.reenable"), instance,
            new("docs", "Docs", "Docs", false), RootRegistrationState.Active);
        var disabled = new RootRegistration(root.AdapterId, instance, root.RootId, root.UniquenessKey, root.Label,
            root.DirectoryName, root.CustomEntry, RootRegistrationState.Disabled, root.RegisteredAt, root.IdentityScope);
        var remote = new ReenableTransport(instance);
        bool expectConflict = remoteChange != ReenableRemoteChange.None;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(65));
        Guid acceptedItem = Guid.Empty;
        MirrorPulseLocalFileBinding? originalBinding = null;
        Guid[] originals = [];
        string seedRevision = Convert.ToHexString(SHA256.HashData("accepted baseline"u8));
        try
        {
            registry.Register(new(paths.SyncRootPath, "0.1.0", Guid.NewGuid(), [1, 2, 3]));
            for (int owner = 0; owner < 2; owner++)
            {
                var router = new MirrorPulseRootRouter(paths.SyncRootPath, [owner == 0 ? root : disabled]);
                var state = new MirrorPulseCfSharpStateSession(paths);
                await using var fileSystem = new MirrorPulseCloudFileSystemBuilder(paths).WithStateStore(state)
                    .WithContentProvider(MirrorPulseDemandProvider.CreateWithoutAdapters(paths.SyncRootPath)).Build();
                await fileSystem.StartAsync(deadline.Token);
                await using var feed = fileSystem.CreateLocalChangeFeed(new() { BatchSize = 1 });
                await feed.StartAsync(deadline.Token);
                await using var catalog = await MirrorPulseProductCatalog.OpenAsync(paths, deadline.Token);
                var source = new MirrorPulseJournalUploadSource(feed, router, catalog, _ => true);
                string file = Path.Combine(paths.SyncRootPath, "Docs", "reenabled.txt");
                var cloud = fileSystem.GetFile("Docs/reenabled.txt");
                MirrorPulseJournalUploadPump CreatePump() => new(feed, router, catalog, remote, remote, state,
                    paths.SyncRootPath, paths.DataRootPath, _ => true,
                    new MirrorPulseJournalUploadCompletion(feed, state, new BackoffPolicy(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5))),
                    ranges: remote, directories: remote, fileSystem: fileSystem);
                if (owner == 0)
                {
                    (await new MirrorPulseRootPopulationCoordinator(fileSystem, feed).PopulateAsync(router, deadline.Token)).ThrowIfAnyFailed();
                    await File.WriteAllTextAsync(file, "accepted baseline", deadline.Token);
                    // A single write can deliver Create and ContentUpdate in separate
                    // native batches. Capture the complete baseline before starting
                    // conversion, without acknowledging or draining any original.
                    MirrorPulseWorkerChangeCommand[] seedCommands;
                    Guid[] seedIds = [];
                    long stableSince = Stopwatch.GetTimestamp();
                    while (true)
                    {
                        var seed = await source.ReadBeforeRequestedRescanAsync(deadline.Token);
                        seedCommands = seed.CompleteWindow?.Where(command =>
                            command.RelativePath == "reenabled.txt" && !command.IsDirectory).ToArray() ?? [];
                        var current = seedCommands.Select(command => command.OperationId).ToArray();
                        if (!seedIds.SequenceEqual(current))
                        {
                            seedIds = current;
                            stableSince = Stopwatch.GetTimestamp();
                        }
                        if (seedIds.Length != 0 && Stopwatch.GetElapsedTime(stableSince) >= TimeSpan.FromSeconds(1))
                            break;
                        await Task.Delay(50, deadline.Token);
                    }
                    Guid[] seedItems = seedCommands.Where(command => command.ItemId is not null).Select(command => command.ItemId!.Value).Distinct().ToArray();
                    await using (var seedPump = CreatePump())
                    {
                        await seedPump.StartAsync(deadline.Token);
                        long? quietSince = null;
                        while (true)
                        {
                            // Inspecting the native handle during conversion can break the
                            // protection required to publish this same confirmation.
                            var uploads = remote.Uploads;
                            if (uploads.Length == 0 || (await catalog.ReadContentConfirmationReceiptAsync(
                                uploads[0].Operation, deadline.Token))?.MayAcknowledge != true)
                            {
                                await Task.Delay(25, deadline.Token);
                                continue;
                            }
                            Assert.HasCount(1, uploads);
                            var snapshot = await cloud.InspectAsync(deadline.Token);
                            bool accepted = snapshot.IsPlaceholder && snapshot.RemoteRevision == seedRevision;
                            if (accepted && snapshot.ItemId is { } currentItem &&
                                !await ReenableJournalContainsAsync(state.OpenStore, seedIds, seedItems.Append(currentItem), deadline.Token))
                            {
                                quietSince ??= Stopwatch.GetTimestamp();
                                if (Stopwatch.GetElapsedTime(quietSince.Value) >= TimeSpan.FromSeconds(1))
                                {
                                    var binding = snapshot.LocalBinding!;
                                    acceptedItem = snapshot.ItemId!.Value;
                                    originalBinding = new(binding.VolumeSerialNumber, binding.SyncRootFileId, binding.LocalFileId);
                                    break;
                                }
                            }
                            else quietSince = null;
                            await Task.Delay(25, deadline.Token);
                        }
                    }
                    TestContext.WriteLine("ReenabledRootCheckpoint: seedUploadConfirmed=True; seedJournalDrained=True; observationUsesPublicRepositories=True.");
                    Assert.IsTrue((await catalog.ReadContentConfirmationReceiptAsync(remote.Uploads[0].Operation, deadline.Token))!.MayAcknowledge);
                    router.ReplaceRegistrations([disabled]);
                    await File.WriteAllTextAsync(file, "latest offline edit", deadline.Token);
                    // The native edit is durable even if an attribute observation has
                    // requested reconciliation. The disabled pump below owns that recovery.
                    while (originals.Length == 0)
                    {
                        await using var transaction = await state.OpenStore.BeginTransactionAsync(deadline.Token);
                        var rows = await transaction.Operations.ListByItemIdAsync(acceptedItem, 64, deadline.Token);
                        await transaction.RollbackAsync(deadline.Token);
                        originals = rows.Where(row => row.Kind == CloudStateOperationKind.ContentUpdate)
                            .Select(row => row.OperationId).ToArray();
                        if (originals.Length != 0) break;
                        await Task.Delay(25, deadline.Token);
                    }
                    TestContext.WriteLine($"ReenabledRootCheckpoint: disabled=True; originalCount={originals.Length}; offlineEditObserved=True.");
                    if (remoteChange == ReenableRemoteChange.Edit) remote.Seed("concurrent remote edit"u8.ToArray());
                    if (remoteChange == ReenableRemoteChange.Move) remote.MoveTo("moved-remotely.txt");
                }
                int statBefore = remote.Stats;
                int callsBefore = remote.Calls;
                await using (var pump = CreatePump())
                {
                    await pump.StartAsync(deadline.Token);
                    // Observe an actual running disabled pump across several polls,
                    // including a new SDK/store owner, without touching the source.
                    await Task.Delay(600, deadline.Token);
                    MirrorPulseJournalUploadBatch pending;
                    while ((pending = await source.ReadBeforeRequestedRescanAsync(deadline.Token)).CompleteWindow?
                        .Any(command => originals.Contains(command.OperationId)) != true)
                        await Task.Delay(25, deadline.Token);
                    Assert.AreEqual(statBefore, remote.Stats); Assert.AreEqual(callsBefore, remote.Calls); Assert.HasCount(1, remote.Uploads);
                    Assert.IsEmpty(pending.ReadyCommands); Assert.IsGreaterThan(0, pending.DeferredCount);
                    await AssertOriginalsAsync(expectedPresent: true);
                    var snapshot = await cloud.InspectAsync(deadline.Token);
                    var native = snapshot.LocalBinding!;
                    Assert.AreEqual(originalBinding, new(native.VolumeSerialNumber, native.SyncRootFileId, native.LocalFileId));
                    var command = pending.CompleteWindow!.First(value => originals.Contains(value.OperationId));
                    Assert.AreEqual(seedRevision, await MirrorPulseJournalUploadRevisionGuard.ReadAcknowledgedRevisionAsync(
                        state.OpenStore, command, "Docs/reenabled.txt", cancellationToken: deadline.Token));
                    if (owner == 0) continue;

                    // Include durable unbound observations for the same disabled path. The
                    // original bound entries above remain required across both owners.
                    var beforeEnable = pending.CompleteWindow!.Where(value => value.InstanceId == instance &&
                        value.RootKey == root.UniquenessKey && value.RelativePath == "reenabled.txt" &&
                        value.Kind == MirrorPulseWorkerChangeKind.ContentUpdate && !value.IsDirectory &&
                        (value.ItemId is null || value.ItemId == acceptedItem)).ToArray();
                    TestContext.WriteLine($"ReenabledRootBeforeEnable: originals={originals.Length}; " +
                        $"bound={beforeEnable.Count(observation => observation.ItemId is not null)}; " +
                        $"unbound={beforeEnable.Count(observation => observation.ItemId is null)}.");
                    router.ReplaceRegistrations([root]);
                    Assert.AreEqual(root.RootId, router.Registrations.Single().RootId);
                    long? settledSince = null;
                    while (true)
                    {
                        bool settled = expectConflict ? (await catalog.ReadUploadConflictsAsync(cancellationToken: deadline.Token)).Count > 0 :
                            remote.Uploads.Length == 2 && !await ReenableJournalContainsAsync(state.OpenStore, originals, [acceptedItem], deadline.Token);
                        if (settled)
                        {
                            settledSince ??= Stopwatch.GetTimestamp();
                            if (Stopwatch.GetElapsedTime(settledSince.Value) >= TimeSpan.FromSeconds(1)) break;
                        }
                        else settledSince = null;
                        await Task.Delay(25, deadline.Token);
                    }
                    Assert.IsGreaterThan(statBefore, remote.Stats);
                    Assert.AreEqual("latest offline edit", await File.ReadAllTextAsync(file, deadline.Token));
                    Assert.HasCount(expectConflict ? 1 : 2, remote.Uploads);
                    Assert.AreEqual(expectConflict ? 1 : 2, remote.UploadAttempts);
                    string expectedRemoteContent = remoteChange switch
                    {
                        ReenableRemoteChange.Edit => "concurrent remote edit",
                        ReenableRemoteChange.Move => "accepted baseline",
                        _ => "latest offline edit"
                    };
                    Assert.AreEqual(expectedRemoteContent, System.Text.Encoding.UTF8.GetString(remote.Bytes!));
                    await AssertOriginalsAsync(expectedPresent: expectConflict);
                    var current = await cloud.InspectAsync(deadline.Token);
                    Assert.AreEqual(acceptedItem, current.ItemId);
                    var currentBinding = current.LocalBinding!;
                    Assert.AreEqual(originalBinding, new(currentBinding.VolumeSerialNumber, currentBinding.SyncRootFileId, currentBinding.LocalFileId));
                    if (expectConflict)
                    {
                        var conflicts = await catalog.ReadUploadConflictsAsync(cancellationToken: deadline.Token);
                        Assert.IsTrue(conflicts.All(conflict => conflict.LocalRevision == seedRevision &&
                            conflict.RemoteRevision == remote.RevisionAtOriginalPath));
                        foreach (var conflict in conflicts)
                        {
                            Assert.AreEqual("Docs/reenabled.txt", conflict.RelativePath.Replace(Path.DirectorySeparatorChar, '/'));
                            Assert.Contains(conflict.ChangeId,
                                beforeEnable.Select(observation => observation.OperationId.ToString("D")).ToArray(),
                                "An upload conflict must retain an exact observation seen while the root was still disabled.");
                        }
                    }
                    else
                    {
                        Assert.AreEqual(seedRevision, remote.Uploads[1].Baseline);
                        Assert.IsTrue((await catalog.ReadContentConfirmationReceiptAsync(remote.Uploads[1].Operation, deadline.Token))!.MayAcknowledge);
                    }
                    TestContext.WriteLine($"ReenabledRoot: twoSdkOwners=True; stableRootAndNativeBinding=True; disabledSourceCalls=0; " +
                        $"originalCount={originals.Length}; retainedBaseline=True; remoteChange={remoteChange}; " +
                        $"conditionalUpload={!expectConflict}; preservedConflict={expectConflict}; strictHostIntegration=False; transportFixture=True.");
                }

                async Task AssertOriginalsAsync(bool expectedPresent)
                {
                    await using var transaction = await state.OpenStore.BeginTransactionAsync(deadline.Token);
                    foreach (Guid id in originals)
                        Assert.AreEqual(expectedPresent, await transaction.Operations.GetAsync(id, deadline.Token) is not null);
                    await transaction.RollbackAsync(deadline.Token);
                }
            }
        }
        finally
        {
            string log = Path.Combine(paths.DataRootPath, "logs", "mirrorpulse.log");
            if (File.Exists(log)) foreach (string line in File.ReadLines(log).TakeLast(12)) TestContext.WriteLine(line);
            registry.Unregister(paths.SyncRootPath);
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static async Task<bool> ReenableJournalContainsAsync(ICloudStateStore store, IEnumerable<Guid> originalIds,
        IEnumerable<Guid> itemIds, CancellationToken token)
    {
        await using var transaction = await store.BeginTransactionAsync(token);
        bool pending = false;
        foreach (Guid id in originalIds) pending |= await transaction.Operations.GetAsync(id, token) is not null;
        foreach (Guid id in itemIds.Distinct()) pending |= (await transaction.Operations.ListByItemIdAsync(id, 1, token)).Count != 0;
        await transaction.RollbackAsync(token); return pending;
    }

    private sealed class ReenableTransport(InstanceId instance) : IMirrorPulseWorkerUploadTransport, IMirrorPulseWorkerStatTransport,
        IMirrorPulseWorkerDirectoryPageSource, IMirrorPulseWorkerRangeTransport
    {
        private const string OriginalPath = "reenabled.txt";
        private string _remotePath = OriginalPath;
        private int _stats;
        private int _calls;
        private int _uploadAttempts;
        public int Stats => Volatile.Read(ref _stats);
        public int Calls => Volatile.Read(ref _calls);
        public int UploadAttempts => Volatile.Read(ref _uploadAttempts);
        public byte[]? Bytes { get; private set; }
        public string? Revision => Bytes is null ? null : Convert.ToHexString(SHA256.HashData(Bytes));
        public string? RevisionAtOriginalPath => _remotePath == OriginalPath ? Revision : null;
        private readonly System.Collections.Concurrent.ConcurrentQueue<(Guid Operation, string? ExpectedRevision)> _uploads = new();
        public (Guid Operation, string? Baseline)[] Uploads => _uploads.ToArray();
        public void Seed(byte[] bytes) => Bytes = bytes;
        public void MoveTo(string path) => _remotePath = path;
        private void RequireRoute(InstanceId actual, string? rootKey)
        { Assert.AreEqual(instance, actual); Assert.AreEqual("docs", rootKey); }
        public ValueTask<string?> StatAsync(MirrorPulseWorkerStatRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Interlocked.Increment(ref _calls);
            RequireRoute(request.InstanceId, request.RootKey);
            Assert.AreEqual(OriginalPath, request.NormalizedPath);
            Interlocked.Increment(ref _stats);
            return ValueTask.FromResult(RevisionAtOriginalPath);
        }
        public ValueTask<MirrorPulseWorkerDirectoryPage> ReadDirectoryPageAsync(MirrorPulseWorkerDirectoryPageRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Interlocked.Increment(ref _calls);
            RequireRoute(request.InstanceId, request.RootKey);
            Assert.AreEqual(string.Empty, request.NormalizedPath); Assert.IsTrue(request.ContinuationCursor.IsEmpty);
            return ValueTask.FromResult(new MirrorPulseWorkerDirectoryPage(Bytes is null ? [] :
                [new("reenable:file", Revision!, "File", _remotePath, Bytes.LongLength, null, null, false)], ReadOnlyMemory<byte>.Empty, true));
        }
        public ValueTask<Stream> ReadRangeAsync(MirrorPulseWorkerReadRangeRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Interlocked.Increment(ref _calls);
            RequireRoute(request.InstanceId, request.RootKey); Assert.AreEqual(_remotePath, request.NormalizedPath);
            return ValueTask.FromResult<Stream>(new MemoryStream(Bytes!.AsSpan(checked((int)request.Offset), checked((int)request.Length)).ToArray()));
        }
        public async ValueTask<string> UploadAsync(MirrorPulseWorkerUploadRequest request, CancellationToken token)
        {
            Interlocked.Increment(ref _calls);
            Interlocked.Increment(ref _uploadAttempts);
            RequireRoute(request.InstanceId, request.RootKey); Assert.AreEqual(OriginalPath, request.NormalizedPath);
            Assert.AreEqual(request.ExpectedRevision, RevisionAtOriginalPath); Assert.IsNotNull(request.OperationId);
            using var output = new MemoryStream(); await request.Content.CopyToAsync(output, token);
            byte[] bytes = output.ToArray(); Assert.AreEqual(request.Length, bytes.LongLength);
            Assert.AreEqual(request.ExpectedContentSha256, Convert.ToHexString(SHA256.HashData(bytes)));
            Bytes = bytes; _uploads.Enqueue((request.OperationId.Value, request.ExpectedRevision)); return Revision!;
        }
    }
}
