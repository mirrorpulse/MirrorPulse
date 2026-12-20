using System.Runtime.Versioning;
using System.Security.Cryptography;
using CfSharp;
using MirrorPulse.CloudFiles.CfSharp;
using MirrorPulse.Core.CloudFiles;
using MirrorPulse.Core.Configuration;

namespace MirrorPulse.CloudFiles.CfSharp.Tests;

[SupportedOSPlatform("windows10.0.26100")]
[TestClass]
public sealed class MirrorPulseReadOnlyHydrationTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles")]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReleasedOnlinePlaceholderRequiresAnUnboundProjectionForRecoverableCreation(bool retainedBinding)
    {
        if (Environment.GetEnvironmentVariable("MIRRORPULSE_NATIVE_TEST") != "1")
            Assert.Inconclusive("Requires the disposable NativeCloudFiles verification environment.");
        MirrorPulseNamespaceExecutionSessionTests.AssertExpectedArchitecture();

        var scratch = Directory.CreateTempSubdirectory("mp-online-remount-");
        var paths = new MirrorPulseStoragePaths(Path.Combine(scratch.FullName, "sync"), Path.Combine(scratch.FullName, "data"));
        var registry = new CfSharpMirrorPulseCloudRootRegistry();
        var registration = new MirrorPulseSyncRootDefinition(paths.SyncRootPath, "0.1.0", Guid.NewGuid(), [7, 2, 3]);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var token = deadline.Token;
        byte[] content = [1, 2, 3, 4, 5];
        var identity = new CloudPlaceholderIdentity(Guid.NewGuid(), "original-remote", "first");
        var specification = CloudFilePlaceholderSpec.CreateBuilder("online.bin", identity, content.Length).WithInSyncState(true).Build();
        var creation = new CloudPlaceholderCreationRequest(Guid.NewGuid(), specification);

        CloudFileSystem Open(MirrorPulseCfSharpStateSession state) => new MirrorPulseCloudFileSystemBuilder(paths)
            .WithStateStore(state).WithContentProvider(new FixtureContent(content)).Build();

        bool registered = false;
        try
        {
            registry.Register(registration);
            registered = true;
            var source = new MirrorPulseCfSharpStateSession(paths);
            CloudLocalFileBinding original;
            await using (var active = Open(source))
            {
                await active.StartAsync(token);
                (await active.Root.CreatePlaceholdersAsync([specification], cancellationToken: token)).ThrowIfAnyFailed();
                var snapshot = await active.GetFile(specification.Name).InspectAsync(token);
                Assert.AreEqual(CloudContentAvailability.OnlineOnly, snapshot.ContentAvailability);
                original = snapshot.LocalBinding ?? throw new InvalidDataException("Missing original file identity.");
                await using var transaction = await source.OpenStore.BeginTransactionAsync(token);
                var row = await transaction.Items.GetByItemIdAsync(identity.ItemId, token);
                Assert.IsNotNull(row);
                Assert.IsFalse(row.IsTombstone);
                // Readable fixture variants cover both a prior durable native association and
                // an original remote projection that has not yet acquired one.
                await transaction.Items.UpsertAsync(new(row.ItemId, row.RemoteId, row.RelativePath, row.Kind,
                    row.RemoteRevision, retainedBinding ? snapshot.LocalFileId ?? throw new InvalidDataException("Missing placeholder file index.") : null,
                    false, row.UpdatedAt), token);
                await transaction.CommitAsync(token);
            }
            registry.Unregister(paths.SyncRootPath);
            registered = false;
            Assert.IsFalse(File.Exists(Path.Combine(paths.SyncRootPath, specification.Name)));
            registry.Register(registration);
            registered = true;
            CloudLocalFileBinding? current = null;
            await using (var remount = Open(new MirrorPulseCfSharpStateSession(paths)))
            {
                await remount.StartAsync(token);
                var result = (await remount.Root.CreateRecoverablePlaceholdersAsync([creation], cancellationToken: token)).Single();
                var snapshot = await remount.GetFile(specification.Name).InspectAsync(token);
                TestContext.WriteLine($"ReleaseRemount retainedBinding={retainedBinding}; result={result.Status}; published={snapshot.Exists}.");
                if (retainedBinding)
                {
                    Assert.AreEqual(CloudPlaceholderCreationRecoveryStatus.Conflict, result.Status);
                    Assert.IsFalse(snapshot.Exists);
                    return;
                }
                Assert.AreEqual(CloudPlaceholderCreationRecoveryStatus.Created, result.Status);
                Assert.IsNotNull(result.Receipt);
                Assert.AreEqual(identity.ItemId, snapshot.ItemId);
                Assert.AreEqual(CloudContentAvailability.OnlineOnly, snapshot.ContentAvailability);
                current = snapshot.LocalBinding ?? throw new InvalidDataException("Missing recreated file identity.");
                Assert.AreNotEqual(original.LocalFileId, current.LocalFileId);
            }
            await using var reopened = Open(new MirrorPulseCfSharpStateSession(paths));
            await reopened.StartAsync(token);
            var recovered = await reopened.Root.RecoverPlaceholderCreationAsync(creation, token);
            Assert.AreEqual(CloudPlaceholderCreationRecoveryStatus.Recovered, recovered.Status);
            var file = reopened.GetFile(specification.Name);
            Assert.AreEqual(current, (await file.InspectAsync(token)).LocalBinding);
            CollectionAssert.AreEqual(content, await File.ReadAllBytesAsync(file.FullPath, token));
        }
        finally
        {
            if (registered) registry.Unregister(paths.SyncRootPath);
            scratch.Delete(recursive: true);
        }
    }

    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles")]
    public async Task ProtectedConversionRetainsOriginalContentObservations()
    {
        if (Environment.GetEnvironmentVariable("MIRRORPULSE_NATIVE_TEST") != "1")
            Assert.Inconclusive("Requires the disposable NativeCloudFiles verification environment.");
        MirrorPulseNamespaceExecutionSessionTests.AssertExpectedArchitecture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(100));
        var token = deadline.Token;
        foreach (var (length, descriptor, planned, immediate) in new[]
        {
            (0, true, false, false), (4097, false, false, false), (4097, true, false, false),
            (41, false, false, false), (41, true, false, false), (41, false, true, false), (41, true, true, false)
        }.Concat(Enumerable.Repeat((41, true, true, true), 6)).Concat(Enumerable.Repeat((41, true, true, false), 5)))
        {
            string directory = Path.Combine(Path.GetTempPath(), "MirrorPulse-native-tests", Guid.NewGuid().ToString("N"));
            var paths = new MirrorPulseStoragePaths(Path.Combine(directory, "sync"), Path.Combine(directory, "data"));
            var registry = new CfSharpMirrorPulseCloudRootRegistry();
            byte[] bytes = Enumerable.Repeat((byte)0x45, length).ToArray();
            var provider = new FixtureContent(bytes);
            registry.Register(new(paths.SyncRootPath, "0.1.0", Guid.NewGuid(), [1, 2, 3]));
            try
            {
                var state = new MirrorPulseCfSharpStateSession(paths);
                CloudOperationJournalEntry[] originals;
                await using (var owner = new MirrorPulseCloudFileSystemBuilder(paths)
                    .WithStateStore(state).WithContentProvider(provider).Build())
                {
                    await owner.StartAsync(token);
                    await using var feed = owner.CreateLocalChangeFeed();
                    await feed.StartAsync(token);
                    var file = owner.GetFile("import.bin");
                    if (planned)
                    {
                        await using var transaction = await state.OpenStore.BeginTransactionAsync(token);
                        await transaction.Items.UpsertAsync(new CloudItemState(Guid.NewGuid(), "local-import",
                            file.RelativePath, CloudItemKind.File, null, null, false, DateTimeOffset.UtcNow), token);
                        await transaction.CommitAsync(token);
                    }
                    await File.WriteAllBytesAsync(file.FullPath, [], token);
                    // Wait for the ordinary creation to own its identity before converting it.
                    var ordinary = await file.InspectAsync(token);
                    while (ordinary.ItemId is null || !(await ReadJournalAsync(state, token)).Any(row => row.Kind == CloudStateOperationKind.Create))
                    {
                        await Task.Delay(100, token);
                        ordinary = await file.InspectAsync(token);
                    }
                    Assert.IsNotNull(ordinary.LocalBinding);
                    Assert.IsFalse(ordinary.IsPlaceholder);
                    var identity = new CloudPlaceholderIdentity(ordinary.ItemId.Value, ordinary.RemoteId ?? "local-import");
                    if (planned && descriptor)
                    {
                        await MirrorPulseNamespaceBirthIdentityProjection.BindImportAsync(state.OpenStore, identity,
                            file.RelativePath, ordinary.LocalBinding.LocalFileId, token);
                        await MirrorPulseNamespaceBirthIdentityProjection.BindImportAsync(state.OpenStore, identity,
                            file.RelativePath, ordinary.LocalBinding.LocalFileId, token);
                    }
                    if (length != 0)
                    {
                        await using var writer = new FileStream(file.FullPath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read,
                            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                        writer.SetLength(0);
                        await writer.WriteAsync(bytes, token);
                        await writer.FlushAsync(token);
                        writer.Flush(flushToDisk: true);
                        writer.Position = 0;
                        CollectionAssert.AreEqual(SHA256.HashData(bytes), await SHA256.HashDataAsync(writer, token));
                    }
                    // Exercise conversion directly after closing the writer as well as after
                    // the source has had time to publish its ordinary-file observations.
                    if (!immediate && planned && descriptor)
                        await MirrorPulseNamespaceCreationCoordinator.SettleImportNotificationsAsync(state.OpenStore, token);
                    else if (!immediate) await Task.Delay(200, token);
                    CloudOperationJournalEntry[] before = immediate ? [] : await ReadContentJournalAsync(state, token);
                    var receipt = await file.RunProtectedLocalOperationAsync(
                        CloudProtectedLocalOperationRequest.ForLocalConversion(ordinary.LocalBinding, identity),
                        async (scope, stop) =>
                        {
                            if (descriptor)
                                await scope.ApplyAccessDescriptorAsync(await scope.ReadAccessDescriptorAsync(stop), stop);
                        }, token);
                    Assert.AreEqual(CloudProtectedLocalOperationOutcome.Completed, receipt.Outcome);
                    Assert.IsTrue(receipt.NativeIdentityPrepared && receipt.DurableProjectionCommitted && receipt.Drained);
                    await Task.Delay(1500, token);
                    var after = await file.InspectAsync(token);
                    Assert.AreEqual(ordinary.LocalBinding, after.LocalBinding);
                    Assert.AreEqual(identity.ItemId, after.ItemId);
                    Assert.IsTrue(after.IsPlaceholder);
                    CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(file.FullPath, token));
                    originals = await ReadContentJournalAsync(state, token);
                    TestContext.WriteLine($"ProtectedImport length={length} descriptor={descriptor} planned={planned} immediate={immediate} before={before.Length} " +
                        $"beforeUnbound={before.Count(row => row.ItemId is null)} after={originals.Length} " +
                        $"afterUnbound={originals.Count(row => row.ItemId is null)}");
                    Assert.IsTrue(originals.All(row => row.ItemId is null || row.ItemId == identity.ItemId));
                    if (planned && descriptor)
                    {
                        Assert.IsNotEmpty(originals);
                        Assert.IsTrue(originals.Any(row => row.ItemId == identity.ItemId));
                        // The six product runs must publish only bound originals. The direct
                        // SDK control omits the product wait and can cross a deferred Size.
                        if (!immediate) Assert.IsTrue(originals.All(row => row.ItemId == identity.ItemId));
                    }
                    if (originals.Any(row => row.ItemId is null))
                    {
                        Assert.IsTrue((await feed.BeginScanAsync(token)).RequiresFullRescan,
                            "Uncertain content must prevent normal admission.");
                    }
                    foreach (var row in before) Assert.IsTrue(originals.Any(entry => entry.OperationId == row.OperationId));
                }

                var reopened = new MirrorPulseCfSharpStateSession(paths);
                await using var next = new MirrorPulseCloudFileSystemBuilder(paths)
                    .WithStateStore(reopened).WithContentProvider(provider).Build();
                await next.StartAsync(token);
                await using var resumed = next.CreateLocalChangeFeed();
                await resumed.StartAsync(token);
                if (originals.Any(row => row.ItemId is null))
                    Assert.IsTrue((await resumed.BeginScanAsync(token)).RequiresFullRescan,
                        "Restart must preserve the reconciliation requirement.");
                var retained = await ReadContentJournalAsync(reopened, token);
                foreach (var row in originals)
                {
                    var actual = retained.Single(entry => entry.OperationId == row.OperationId);
                    Assert.AreEqual(row.Sequence, actual.Sequence);
                    Assert.AreEqual(row.ItemId, actual.ItemId);
                    Assert.AreEqual(row.CreatedAt, actual.CreatedAt);
                    Assert.AreEqual(row.AttemptCount, actual.AttemptCount);
                    Assert.IsTrue(row.Payload.Span.SequenceEqual(actual.Payload.Span));
                }
                Assert.AreEqual(0, provider.Reads);
            }
            finally
            {
                registry.Unregister(paths.SyncRootPath);
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    public async Task ReadOnlyHydrationDoesNotPublishAContentUpdate()
    {
        if (Environment.GetEnvironmentVariable("MIRRORPULSE_NATIVE_TEST") != "1")
            Assert.Inconclusive("Requires the disposable NativeCloudFiles verification environment.");
        MirrorPulseNamespaceExecutionSessionTests.AssertExpectedArchitecture();

        string directory = Path.Combine(Path.GetTempPath(), "MirrorPulse-native-tests", Guid.NewGuid().ToString("N"));
        var paths = new MirrorPulseStoragePaths(Path.Combine(directory, "sync"), Path.Combine(directory, "data"));
        var registry = new CfSharpMirrorPulseCloudRootRegistry();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var token = deadline.Token;
        byte[] expected = new byte[65_537];
        new Random(20261125).NextBytes(expected);
        var provider = new FixtureContent(expected);
        try
        {
            registry.Register(new(paths.SyncRootPath, "0.1.0", Guid.NewGuid(), [1, 2, 3]));
            var state = new MirrorPulseCfSharpStateSession(paths);
            await using var fileSystem = new MirrorPulseCloudFileSystemBuilder(paths)
                .WithStateStore(state).WithContentProvider(provider).Build();
            await fileSystem.StartAsync(token);
            var identity = new CloudPlaceholderIdentity(Guid.NewGuid(), "hydration-fixture-file", "first");
            (await fileSystem.Root.CreatePlaceholdersAsync([
                CloudFilePlaceholderSpec.CreateBuilder("readback.bin", identity, expected.Length).WithInSyncState(true).Build()],
                cancellationToken: token)).ThrowIfAnyFailed();

            await using var feed = fileSystem.CreateLocalChangeFeed();
            await feed.StartAsync(token);
            var file = fileSystem.GetFile("readback.bin");
            Assert.HasCount(0, await ReadContentJournalAsync(state, token));
            CollectionAssert.AreEqual(expected, await File.ReadAllBytesAsync(file.FullPath, token));
            Assert.IsGreaterThan(0, provider.Reads, "The ordinary read must fetch online-only bytes from CfSharp.");
            await Task.Delay(TimeSpan.FromSeconds(4), token);
            var afterRead = await ReadContentJournalAsync(state, token);

            // An ordinary real same-length write is the positive control for an active subscription.
            await using (var writer = new FileStream(file.FullPath, FileMode.Open, FileAccess.Write, FileShare.Read))
            {
                writer.WriteByte((byte)(expected[0] ^ 0xff));
                await writer.FlushAsync(token);
            }
            var beforeWriteIds = afterRead.Select(row => row.OperationId).ToHashSet();
            var writeDeadline = DateTimeOffset.UtcNow.AddSeconds(10);
            CloudOperationJournalEntry[] afterWrite;
            do
            {
                afterWrite = await ReadContentJournalAsync(state, token);
                if (afterWrite.Any(row => !beforeWriteIds.Contains(row.OperationId))) break;
                await Task.Delay(TimeSpan.FromMilliseconds(125), token);
            } while (DateTimeOffset.UtcNow < writeDeadline);

            TestContext.WriteLine($"HydrationReadback: cfSharp={typeof(CloudFileSystem).Assembly.GetName().Version}; "
                + $"callbacks={provider.Reads}; readOnlyContentObservations={afterRead.Length}; "
                + $"contentObservationsAfterOrdinaryWrite={afterWrite.Length}.");
            Assert.IsTrue(afterWrite.Any(row => !beforeWriteIds.Contains(row.OperationId)),
                "The control write must contribute a new durable content observation.");
            Assert.IsEmpty(afterRead, "Hydration through an exclusively read-only handle published durable ContentUpdate.");
        }
        finally
        {
            registry.Unregister(paths.SyncRootPath);
            Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    [DataRow(false)]
    [DataRow(true)]
    public Task RemoteUpdateConvergesAfterOrdinaryReadWithTheFeedRunning(bool hydrate) =>
        RunRemoteChangeAfterHydrationAsync(CloudRemoteChangeKind.FileUpsert, hydrate);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    [DataRow(false)]
    [DataRow(true)]
    public Task RemoteMoveConvergesAfterOrdinaryReadWithTheFeedRunning(bool hydrate) =>
        RunRemoteChangeAfterHydrationAsync(CloudRemoteChangeKind.Move, hydrate);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    [DataRow(false)]
    [DataRow(true)]
    public Task ApprovedRemoteDeleteSettlesWithTheFeedRunning(bool hydrate) =>
        RunRemoteChangeAfterHydrationAsync(CloudRemoteChangeKind.Delete, hydrate);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    [DataRow(false, "truncate")]
    [DataRow(true, "truncate")]
    [DataRow(false, "same-length")]
    [DataRow(true, "same-length")]
    [DataRow(false, "extend")]
    [DataRow(true, "extend")]
    public async Task SourceWriteKeepsItsBindingAfterReopeningTheFeed(bool confirmLocal, string write)
    {
        if (Environment.GetEnvironmentVariable("MIRRORPULSE_NATIVE_TEST") != "1")
            Assert.Inconclusive("Requires the disposable NativeCloudFiles verification environment.");
        MirrorPulseNamespaceExecutionSessionTests.AssertExpectedArchitecture();
        string directory = Path.Combine(Path.GetTempPath(), "MirrorPulse-native-tests", Guid.NewGuid().ToString("N"));
        var paths = new MirrorPulseStoragePaths(Path.Combine(directory, "sync"), Path.Combine(directory, "data"));
        var registry = new CfSharpMirrorPulseCloudRootRegistry();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var token = deadline.Token;
        const string name = "source.bin";
        byte[] accepted = Enumerable.Repeat((byte)0x42, 65_537).ToArray();
        byte[] changed = Enumerable.Repeat((byte)0x34, 74_013).ToArray();
        var identity = new CloudPlaceholderIdentity(Guid.NewGuid(), "fixture-source", "source-v1");
        var provider = new FixtureContent(accepted);
        try
        {
            registry.Register(new(paths.SyncRootPath, "0.1.0", Guid.NewGuid(), [1, 2, 3]));
            var first = new MirrorPulseCfSharpStateSession(paths);
            CloudLocalFileBinding original;
            await using (var setup = new MirrorPulseCloudFileSystemBuilder(paths)
                .WithStateStore(first).WithContentProvider(provider).Build())
            {
                await setup.StartAsync(token);
                var file = setup.GetFile(name);
                if (confirmLocal)
                {
                    await File.WriteAllBytesAsync(file.FullPath, accepted, token);
                    var ordinary = await file.InspectAsync(token);
                    Assert.IsNotNull(ordinary.LocalBinding);
                    var result = await file.ConfirmUploadedContentAsync(new(ordinary.LocalBinding, identity,
                        accepted.Length, SHA256.HashData(accepted), CloudContentPreparation.ConvertRegularFile), token);
                    TestContext.WriteLine($"SourcePreparation: outcome={result.Outcome}; stage={result.Stage}.");
                    Assert.AreEqual(CloudContentConfirmationOutcome.Confirmed, result.Outcome);
                    Assert.AreEqual(CloudContentConfirmationStage.Complete, result.Stage);
                }
                else
                {
                    (await setup.Root.CreatePlaceholdersAsync([
                        CloudFilePlaceholderSpec.CreateBuilder(name, identity, accepted.Length).WithInSyncState(true).Build()],
                        cancellationToken: token)).ThrowIfAnyFailed();
                    CollectionAssert.AreEqual(accepted, await File.ReadAllBytesAsync(file.FullPath, token));
                    Assert.IsGreaterThan(0, provider.Reads, "The remote source must have hydrated through its provider.");
                }
                var ready = await file.InspectAsync(token);
                Assert.AreEqual(identity.ItemId, ready.ItemId);
                Assert.AreEqual(CloudSynchronizationState.InSync, ready.SynchronizationState);
                Assert.IsNotNull(ready.LocalBinding);
                original = ready.LocalBinding;
            }

            CloudOperationJournalEntry[] rows;
            var state = new MirrorPulseCfSharpStateSession(paths);
            await using (var reopened = new MirrorPulseCloudFileSystemBuilder(paths)
                .WithStateStore(state).WithContentProvider(provider).Build())
            {
                await reopened.StartAsync(token);
                await using var feed = reopened.CreateLocalChangeFeed();
                await feed.StartAsync(token);
                var source = reopened.GetFile(name);
                var beforeWrite = await source.InspectAsync(token);
                Assert.AreEqual(original, beforeWrite.LocalBinding);
                Assert.AreEqual(identity.ItemId, beforeWrite.ItemId);
                var before = await ReadContentJournalAsync(state, token);

                Assert.IsEmpty(before);
                if (write == "truncate")
                {
                    // Match the retiring-source fixture's two ordinary writable opens.
                    await File.WriteAllBytesAsync(source.FullPath, [31], token);
                    await File.WriteAllBytesAsync(source.FullPath, changed, token);
                }
                else
                {
                    changed = write == "same-length" ? accepted.ToArray() : [.. accepted, 0x34];
                    if (write == "same-length") changed[0] = 0x34;
                    await using var writer = new FileStream(source.FullPath, FileMode.Open, FileAccess.Write, FileShare.Read);
                    writer.Position = write == "same-length" ? 0 : accepted.Length;
                    writer.WriteByte(0x34);
                    await writer.FlushAsync(token);
                }
                await Task.Delay(TimeSpan.FromSeconds(4), token);
                var afterWrite = await source.InspectAsync(token);
                CollectionAssert.AreEqual(changed, await File.ReadAllBytesAsync(source.FullPath, token));
                Assert.AreEqual(original, afterWrite.LocalBinding);
                Assert.AreEqual(identity.ItemId, afterWrite.ItemId);
                rows = await ReadContentJournalAsync(state, token);
                int unbound = rows.Count(row => row.ItemId is null);
                int bound = rows.Count(row => row.ItemId == identity.ItemId);
                TestContext.WriteLine($"SourceWriteBinding: confirmLocal={confirmLocal}; write={write}; beforeWrite={before.Length}; " +
                    $"bound={bound}; unbound={unbound}; foreign={rows.Length - bound - unbound}.");
                Assert.IsGreaterThan(0, bound, "The actual dirty write must retain its current original observation.");
                Assert.AreEqual(0, unbound, "This SDK-only control keeps a single object and path throughout the real write.");
                Assert.AreEqual(rows.Length, bound, "No content observation may belong to another item.");
            }

            // Reopen before any acknowledgement. Late notices may append rows, but cannot replace originals.
            var next = new MirrorPulseCfSharpStateSession(paths);
            await using var owner = new MirrorPulseCloudFileSystemBuilder(paths)
                .WithStateStore(next).WithContentProvider(provider).Build();
            await owner.StartAsync(token);
            await using var resumed = owner.CreateLocalChangeFeed();
            await resumed.StartAsync(token);
            var retained = await ReadContentJournalAsync(next, token);
            Assert.IsTrue(retained.All(row => row.ItemId == identity.ItemId));
            Assert.IsGreaterThanOrEqualTo(rows.Length, retained.Length);
            for (int index = 0; index < rows.Length; index++)
            {
                var expected = rows[index];
                var actual = retained[index];
                Assert.AreEqual(expected.OperationId, actual.OperationId);
                Assert.AreEqual(expected.Sequence, actual.Sequence);
                Assert.AreEqual(expected.CreatedAt, actual.CreatedAt);
                Assert.AreEqual(expected.AttemptCount, actual.AttemptCount);
                Assert.AreEqual(expected.RetryAfter, actual.RetryAfter);
                Assert.IsTrue(expected.Payload.Span.SequenceEqual(actual.Payload.Span));
            }
        }
        finally
        {
            registry.Unregister(paths.SyncRootPath);
            Directory.Delete(directory, recursive: true);
        }
    }

    private async Task RunRemoteChangeAfterHydrationAsync(CloudRemoteChangeKind kind, bool hydrate)
    {
        if (Environment.GetEnvironmentVariable("MIRRORPULSE_NATIVE_TEST") != "1")
            Assert.Inconclusive("Requires the disposable NativeCloudFiles verification environment.");
        MirrorPulseNamespaceExecutionSessionTests.AssertExpectedArchitecture();

        string directory = Path.Combine(Path.GetTempPath(), "MirrorPulse-native-tests", Guid.NewGuid().ToString("N"));
        var paths = new MirrorPulseStoragePaths(Path.Combine(directory, "sync"), Path.Combine(directory, "data"));
        var registry = new CfSharpMirrorPulseCloudRootRegistry();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var token = deadline.Token;
        const string name = "readback.bin";
        const string remoteId = "remote-resident-file";
        Guid itemId = Guid.NewGuid();
        var initial = Enumerable.Repeat((byte)0x42, 65_537).ToArray();
        var replacement = Enumerable.Repeat((byte)0x39, 91_017).ToArray();
        var provider = new FixtureContent(initial);
        DateTimeOffset originalTime = new(2026, 11, 25, 1, 0, 0, TimeSpan.Zero);
        try
        {
            registry.Register(new(paths.SyncRootPath, "0.1.0", Guid.NewGuid(), [1, 2, 3]));
            var state = new MirrorPulseCfSharpStateSession(paths);
            await using var fileSystem = new MirrorPulseCloudFileSystemBuilder(paths)
                .WithStateStore(state).WithContentProvider(provider).Build();
            await fileSystem.StartAsync(token);
            await using var feed = fileSystem.CreateLocalChangeFeed();
            await feed.StartAsync(token);

            var birth = new CloudRemoteChange("birth", CloudRemoteChangeKind.FileUpsert, remoteId, "v1",
                CloudItemKind.File, name, itemId, length: initial.Length,
                metadata: CloudPlaceholderMetadata.CreateFileBuilder().WithLastWriteTime(originalTime).Build());
            var born = await fileSystem.ApplyRemoteChangesAsync(
                new("resident-birth", ReadOnlyMemory<byte>.Empty, [birth], new byte[] { 1 }), cancellationToken: token);
            Assert.AreEqual(CloudRemoteApplyEntryStatus.Applied, born.Entries.Single().Status);

            var file = fileSystem.GetFile(name);
            await Task.Delay(TimeSpan.FromSeconds(2), token);
            var beforeRead = await file.InspectAsync(token);
            var afterBirth = await ReadItemJournalKindsAsync(state, itemId, token);
            if (hydrate)
            {
                CollectionAssert.AreEqual(initial, await File.ReadAllBytesAsync(file.FullPath, token));
                Assert.IsGreaterThan(0, provider.Reads, "The first ordinary read must hydrate the placeholder.");
            }
            await Task.Delay(TimeSpan.FromSeconds(3), token);
            var afterRead = await file.InspectAsync(token);
            var beforeChange = await ReadItemJournalKindsAsync(state, itemId, token);

            if (kind == CloudRemoteChangeKind.Delete)
            {
                await VerifyApprovedDeleteAsync(fileSystem, state, file, itemId, remoteId, hydrate, beforeChange, token);
                return;
            }
            bool move = kind == CloudRemoteChangeKind.Move;
            string target = move ? "moved.bin" : name;
            if (!move) provider.ReplaceContent(replacement);
            var change = new CloudRemoteChange("change", kind, remoteId, "v2", CloudItemKind.File, target, itemId,
                previousRemoteRevision: "v1", previousRelativePath: move ? name : null, length: move ? null : replacement.Length,
                metadata: move ? null : CloudPlaceholderMetadata.CreateFileBuilder().WithLastWriteTime(originalTime.AddHours(1)).Build());
            var applied = await fileSystem.ApplyRemoteChangesAsync(
                new("resident-change", new byte[] { 1 }, [change], new byte[] { 2 }), cancellationToken: token);
            var entry = applied.Entries.Single();
            var conflict = applied.ConflictIds.Count == 1
                ? await fileSystem.GetRemoteConflictAsync(applied.ConflictIds[0], token)
                : null;
            TestContext.WriteLine($"ResidentRemoteChange: kind={kind}; hydrate={hydrate}; beforeRead={beforeRead.SynchronizationState} / {beforeRead.ContentAvailability}; " +
                $"afterRead={afterRead.SynchronizationState} / {afterRead.ContentAvailability}; operationsAfterBirth={string.Join(", ", afterBirth)}; " +
                $"operationsBeforeChange={string.Join(", ", beforeChange)}; outcome={entry.Status}; " +
                $"error={entry.Error?.GetType().Name}; hresult={entry.Error?.HResult:X8}; conflicts={applied.ConflictIds.Count}; reason={conflict?.Conflict.Reason}.");
            Assert.AreEqual(CloudRemoteApplyEntryStatus.Applied, entry.Status);
            Assert.HasCount(0, applied.ConflictIds);
            var movedOrUpdated = fileSystem.GetFile(target);
            var final = await movedOrUpdated.InspectAsync(token);
            Assert.AreEqual("v2", final.RemoteRevision);
            Assert.AreEqual(itemId, final.ItemId);
            if (move)
            {
                Assert.IsFalse((await file.InspectAsync(token)).Exists);
                Assert.AreEqual(afterRead.LocalBinding, final.LocalBinding);
            }
            CollectionAssert.AreEqual(move ? initial : replacement, await File.ReadAllBytesAsync(movedOrUpdated.FullPath, token));
        }
        finally
        {
            registry.Unregister(paths.SyncRootPath);
            Directory.Delete(directory, recursive: true);
        }
    }

    private async Task VerifyApprovedDeleteAsync(CloudFileSystem fileSystem, MirrorPulseCfSharpStateSession state, CloudFile file,
        Guid itemId, string remoteId, bool hydrated, CloudStateOperationKind[] beforeChange, CancellationToken token)
    {
        var delete = new CloudRemoteChange("delete", CloudRemoteChangeKind.Delete, remoteId, "v2",
            CloudItemKind.File, file.RelativePath, itemId, previousRemoteRevision: "v1");
        var applied = await fileSystem.ApplyRemoteChangesAsync(
            new("resident-delete", new byte[] { 1 }, [delete], new byte[] { 2 }), cancellationToken: token);
        var proposed = applied.Entries.Single();
        Assert.AreEqual(CloudRemoteApplyEntryStatus.Conflict, proposed.Status);
        Assert.AreEqual(CloudRemoteConflictReason.Delete, proposed.Conflict?.Reason);
        Assert.IsTrue((await file.InspectAsync(token)).Exists, "The conservative apply must retain the file before approval.");
        Guid conflictId = applied.ConflictIds.Single();
        var beforeApproval = await ReadJournalAsync(state, token);
        var approved = await fileSystem.ResolveRemoteConflictAsync(conflictId, new(CloudRemoteConflictDecision.KeepRemote), token);
        await Task.Delay(TimeSpan.FromSeconds(3), token);
        var remaining = await fileSystem.GetRemoteConflictAsync(conflictId, token);
        var final = await file.InspectAsync(token);
        var originalIds = beforeApproval.Select(row => row.OperationId).ToHashSet();
        var additional = (await ReadJournalAsync(state, token)).Where(row => !originalIds.Contains(row.OperationId)).ToArray();
        TestContext.WriteLine($"ResidentApprovedDelete: hydrate={hydrated}; operationsBeforeChange={string.Join(", ", beforeChange)}; " +
            $"status={approved.Status}; exists={final.Exists}; tombstone={final.IsTombstone}; conflictPending={remaining is not null}; " +
            $"newJournalKinds={string.Join(", ", additional.Select(row => row.Kind))}; " +
            $"error={approved.Error?.GetType().Name}; hresult={approved.Error?.HResult:X8}.");
        Assert.AreEqual(CloudRemoteApplyEntryStatus.Applied, approved.Status);
        Assert.IsFalse(final.Exists);
        Assert.IsTrue(final.IsTombstone);
        Assert.AreEqual(itemId, final.ItemId);
        Assert.AreEqual("v2", final.RemoteRevision);
        Assert.IsNull(remaining);
        Assert.IsFalse(additional.Any(row => row.Kind == CloudStateOperationKind.Delete),
            "The approved remote deletion must not enter the local upload journal.");
    }

    private static async Task<CloudStateOperationKind[]> ReadItemJournalKindsAsync(MirrorPulseCfSharpStateSession state,
        Guid itemId, CancellationToken token)
    {
        await using var read = await state.OpenStore.BeginTransactionAsync(token);
        var records = await read.Operations.ListByItemIdAsync(itemId, 64, token);
        await read.RollbackAsync(token);
        return records.Select(row => row.Kind).ToArray();
    }

    private static async Task<CloudOperationJournalEntry[]> ReadContentJournalAsync(MirrorPulseCfSharpStateSession state, CancellationToken token)
        => (await ReadJournalAsync(state, token)).Where(row => row.Kind == CloudStateOperationKind.ContentUpdate).ToArray();

    private static async Task<IReadOnlyList<CloudOperationJournalEntry>> ReadJournalAsync(MirrorPulseCfSharpStateSession state, CancellationToken token)
    {
        await using var read = await state.OpenStore.BeginTransactionAsync(token);
        var journal = (ICloudOperationJournalPaging)read.Operations;
        long through = await journal.GetHighWaterSequenceAsync(token);
        var page = await journal.ReadPageAsync(0, through, 64, token);
        await read.RollbackAsync(token);
        Assert.IsFalse(page.HasMore, "The isolated journal must fit in the inspected window.");
        return page.Operations;
    }

    private sealed class FixtureContent(byte[] content) : ICloudFileContentProvider
    {
        private int _reads;
        private byte[] _content = content;
        internal int Reads => Volatile.Read(ref _reads);
        internal void ReplaceContent(byte[] replacement) => Volatile.Write(ref _content, replacement);

        public ValueTask<Stream> OpenReadAsync(CloudFileFetchRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _reads);
            return ValueTask.FromResult<Stream>(new MemoryStream(Volatile.Read(ref _content).AsSpan(checked((int)request.Offset),
                checked((int)request.Length)).ToArray(), writable: false));
        }
    }
}
