using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using CfSharp;
using MirrorPulse.CloudFiles.CfSharp;
using MirrorPulse.Core.CloudFiles;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.Packaging;
using MirrorPulse.Core.Security;
using MirrorPulse.Core.State;

namespace MirrorPulse.Core.Tests;

[TestClass]
[DoNotParallelize] // Process and CF runtime startup must not compete with other official fixtures' cold launches.
public sealed class OfficialAdapterAggregateProcessTests
{
    [TestMethod]
    [TestCategory("OfficialPackages")]
    public async Task LatestOfficialReleasesInstallWithoutDetachedSignatureFiles()
    {
        string? aggregateDirectory = Environment.GetEnvironmentVariable("MIRRORPULSE_OFFICIAL_AGGREGATE");
        if (string.IsNullOrWhiteSpace(aggregateDirectory))
        {
            Assert.Inconclusive("Requires the OfficialPackages test environment; run the dedicated verification gate.");
        }

        string manifestPath = Path.Combine(aggregateDirectory, "official-adapters.manifest.json");
        using JsonDocument manifest = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath));
        JsonElement.ArrayEnumerator adapters = manifest.RootElement.EnumerateArray();
        string installationRoot = Path.Combine(Path.GetTempPath(),
            $"MirrorPulse-official-aggregate-{Guid.NewGuid():N}");
        try
        {
            using var trustedKey = MirrorPulseOfficialAdapterTrust.CreatePublicKey();
            await using var catalog = await MirrorPulseProductCatalog.OpenAsync(new MirrorPulseStoragePaths(
                Path.Combine(installationRoot, "sync"), Path.Combine(installationRoot, "data")));
            int count = 0;
            foreach (JsonElement entry in adapters)
            {
                string adapterId = entry.GetProperty("adapterId").GetString()!;
                string version = entry.GetProperty("version").GetString()!;
                string packageName = entry.GetProperty("package").GetString()!;
                string directory = Path.Combine(aggregateDirectory, adapterId);
                string packagePath = Path.Combine(directory, packageName);
                var review = await catalog.ReviewAdapterAsync(packagePath, "win-arm64", null, CancellationToken.None);
                Assert.IsTrue(review.Official && review.Trusted);
                Assert.AreEqual(adapterId, review.Identity.AdapterId);
                Assert.AreEqual(version, review.Version);
                Assert.AreEqual(entry.GetProperty("packageSha256").GetString(), review.PackageSha256, ignoreCase: true);
                Assert.IsEmpty(catalog.ListAdapterPublishers());
                Assert.IsEmpty((await catalog.ReadAdapterTopologyAsync()).Installations);
                using (var archive = ZipFile.OpenRead(packagePath))
                {
                    Assert.IsNotNull(archive.GetEntry(SignedProcessAdapterInstaller.EmbeddedSignaturePath));
                }

                SignedProcessAdapterInstallation installed = await SignedProcessAdapterInstaller.InstallAsync(
                    packagePath, Path.Combine(directory, "absent.signature.json"),
                    installationRoot, "win-x64", trustedKey, MirrorPulseOfficialAdapterTrust.Signer);
                Assert.AreEqual(adapterId, installed.AdapterId);
                Assert.AreEqual(version, installed.Version);
                Assert.IsTrue(File.Exists(installed.ExecutablePath));
                count++;
            }

            Assert.AreEqual(3, count);
        }
        finally
        {
            if (Directory.Exists(installationRoot))
            {
                Directory.Delete(installationRoot, recursive: true);
            }
        }
    }

    [TestMethod]
    [TestCategory("OfficialPackages")]
    public async Task SignedLocalReleaseListsHydratesAndUploadsThroughHostAndCfSharp()
    {
        string? aggregateDirectory = Environment.GetEnvironmentVariable("MIRRORPULSE_OFFICIAL_AGGREGATE");
        if (string.IsNullOrWhiteSpace(aggregateDirectory))
        {
            Assert.Inconclusive("Requires the OfficialPackages test environment; run the dedicated verification gate.");
        }

        using JsonDocument manifest = JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(aggregateDirectory, "official-adapters.manifest.json")));
        JsonElement local = manifest.RootElement.EnumerateArray().Single(item =>
            item.GetProperty("adapterId").GetString() == "com.mirrorpulse.adapter.local");
        string packageDirectory = Path.Combine(aggregateDirectory, "com.mirrorpulse.adapter.local");
        string packagePath = Path.Combine(packageDirectory, local.GetProperty("package").GetString()!);
        string signaturePath = Path.Combine(packageDirectory, local.GetProperty("signature").GetString()!);
        string root = Path.Combine(Path.GetTempPath(), "MirrorPulse-official-local", Guid.NewGuid().ToString("N"));
        string sourceDirectory = Path.Combine(root, "source");
        string secondSourceDirectory = Path.Combine(root, "second-source");
        string syncRoot = Path.Combine(root, "sync");
        var paths = new MirrorPulseStoragePaths(syncRoot, Path.Combine(root, "data"));
        byte[] expected = Encoding.UTF8.GetBytes("signed-local-adapter-content");
        try
        {
            Directory.CreateDirectory(sourceDirectory);
            Directory.CreateDirectory(secondSourceDirectory);
            await File.WriteAllBytesAsync(Path.Combine(sourceDirectory, "note.txt"), expected);
            byte[] secondContent = Encoding.UTF8.GetBytes("independent-local-instance");
            await File.WriteAllBytesAsync(Path.Combine(secondSourceDirectory, "second.txt"), secondContent);
            await using var catalog = await MirrorPulseProductCatalog.OpenAsync(paths);
            string runtime = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64";
            InstalledAdapter installation = await catalog.InstallSignedAdapterAsync(packagePath,
                signaturePath, Path.Combine(root, "installed"), runtime);
            AdapterInstance instance = await catalog.CreateInstanceAsync(installation.InstallId,
                "Local source", new Dictionary<string, string> { ["sourceDirectory"] = sourceDirectory },
                [], Path.Combine(root, "cache", "files"), Path.Combine(root, "cache", "transfers"));
            string rootKey = installation.Manifest.RootDefinitions.Single().Key;
            AdapterInstance secondInstance = await catalog.CreateInstanceAsync(installation.InstallId,
                "Second local source",
                new Dictionary<string, string> { ["sourceDirectory"] = secondSourceDirectory },
                [], Path.Combine(root, "second-cache", "files"),
                Path.Combine(root, "second-cache", "transfers"),
                rootLabels: new Dictionary<string, string> { [rootKey] = "Local 2" });
            MirrorPulseAdapterTopology topology = await catalog.ReadAdapterTopologyAsync();
            Assert.HasCount(2, topology.Roots);
            RootRegistration registration = topology.Roots.Single(item => item.InstanceId == instance.InstanceId);
            RootRegistration secondRegistration = topology.Roots.Single(item =>
                item.InstanceId == secondInstance.InstanceId);
            string diagnostics = Path.Combine(root, "diagnostics");
            await using var supervisor = new AdapterInstanceProcessSupervisor(catalog,
                new WindowsCredentialManagerStore(), diagnosticsDirectory: diagnostics);
            await supervisor.StartAsync(topology);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (true)
            {
                MirrorPulseInstanceRuntimeState? state = await catalog.ReadInstanceRuntimeStateAsync(
                    instance.InstanceId, timeout.Token);
                MirrorPulseInstanceRuntimeState? secondState = await catalog.ReadInstanceRuntimeStateAsync(
                    secondInstance.InstanceId, timeout.Token);
                if (state?.Phase == "Connected" && secondState?.Phase == "Connected")
                {
                    break;
                }

                if (state?.Phase is "Worker failed" or "Worker error" ||
                    secondState?.Phase is "Worker failed" or "Worker error")
                {
                    Assert.Fail($"A signed Local Worker failed: {state?.LastErrorCode}; " +
                        $"{secondState?.LastErrorCode}. " + await WorkerFailureTestDiagnostics.ReadAsync(diagnostics));
                }

                await Task.Delay(50, timeout.Token);
            }

            var router = new MirrorPulseRootRouter(syncRoot, topology.Roots);
            var provider = new MirrorPulseDemandProvider(router, supervisor,
                new MirrorPulseAdapterDirectoryPageSource(supervisor));
            CloudProviderDirectoryPage top = await provider.FetchChildrenAsync(syncRoot,
                ReadOnlyMemory<byte>.Empty, null, timeout.Token);
            Assert.HasCount(2, top.Children);
            CloudPlaceholderSpec adapterRoot = top.Children.Single(item =>
                item.Name == registration.DirectoryName);
            Assert.AreEqual(registration.DirectoryName, adapterRoot.Name);
            CloudProviderDirectoryPage page = await provider.FetchChildrenAsync(
                Path.Combine(syncRoot, registration.DirectoryName),
                adapterRoot.Identity.Encode(), null, timeout.Token);
            CloudFilePlaceholderSpec note = page.Children.OfType<CloudFilePlaceholderSpec>()
                .Single(item => item.Name == "note.txt");
            Assert.AreEqual(expected.LongLength, note.Length);

            await using Stream read = await provider.OpenReadAsync(
                Path.Combine(syncRoot, registration.DirectoryName, "note.txt"),
                note.Identity.Encode(), note.Length, 0, note.Length, timeout.Token);
            byte[] actual = new byte[expected.Length];
            await read.ReadExactlyAsync(actual, timeout.Token);
            CollectionAssert.AreEqual(expected, actual);

            CloudPlaceholderSpec secondRoot = top.Children.Single(item =>
                item.Name == secondRegistration.DirectoryName);
            CloudProviderDirectoryPage secondPage = await provider.FetchChildrenAsync(
                Path.Combine(syncRoot, secondRegistration.DirectoryName),
                secondRoot.Identity.Encode(), null, timeout.Token);
            CloudFilePlaceholderSpec secondNote = secondPage.Children.OfType<CloudFilePlaceholderSpec>()
                .Single(item => item.Name == "second.txt");
            await using Stream secondRead = await provider.OpenReadAsync(
                Path.Combine(syncRoot, secondRegistration.DirectoryName, "second.txt"),
                secondNote.Identity.Encode(), secondNote.Length, 0, secondNote.Length, timeout.Token);
            byte[] secondActual = new byte[secondContent.Length];
            await secondRead.ReadExactlyAsync(secondActual, timeout.Token);
            CollectionAssert.AreEqual(secondContent, secondActual);

            byte[] upload = Encoding.UTF8.GetBytes("uploaded-through-signed-worker");
            await using var content = new MemoryStream(upload, writable: false);
            string revision = await supervisor.UploadAsync(new MirrorPulseWorkerUploadRequest(
                instance.InstanceId, "uploaded.txt", null, content, upload.Length,
                RootKey: registration.UniquenessKey), timeout.Token);
            Assert.IsFalse(string.IsNullOrWhiteSpace(revision));
            CollectionAssert.AreEqual(upload, await File.ReadAllBytesAsync(
                Path.Combine(sourceDirectory, "uploaded.txt"), timeout.Token));
            Assert.AreEqual(revision, await supervisor.StatAsync(new MirrorPulseWorkerStatRequest(
                instance.InstanceId, "uploaded.txt", registration.UniquenessKey), timeout.Token));

            string uploadedPath = Path.Combine(sourceDirectory, "uploaded.txt");
            DateTime writeTime = File.GetLastWriteTimeUtc(uploadedPath);
            byte[] changed = upload.ToArray();
            changed[0] ^= 0xff;
            await File.WriteAllBytesAsync(uploadedPath, changed, timeout.Token);
            File.SetLastWriteTimeUtc(uploadedPath, writeTime);
            Assert.AreEqual(writeTime, File.GetLastWriteTimeUtc(uploadedPath));
            Assert.AreEqual(upload.LongLength, new FileInfo(uploadedPath).Length);
            Assert.AreNotEqual(revision, await supervisor.StatAsync(
                new(instance.InstanceId, "uploaded.txt", registration.UniquenessKey), timeout.Token));
            await using var stale = new MemoryStream(upload, writable: false);
            await Assert.ThrowsExactlyAsync<MirrorPulseWorkerMutationConflictException>(async () => await supervisor.UploadAsync(
                new(instance.InstanceId, "uploaded.txt", revision, stale, upload.LongLength,
                    Guid.NewGuid(), RootKey: registration.UniquenessKey), timeout.Token));
            CollectionAssert.AreEqual(changed, await File.ReadAllBytesAsync(uploadedPath, timeout.Token));

            string pageDirectory = Path.Combine(sourceDirectory, "paged");
            Directory.CreateDirectory(pageDirectory);
            using var pagingTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            for (int index = 0; index < 130; index++)
                await File.WriteAllTextAsync(Path.Combine(pageDirectory, $"file-{index:D3}.txt"), string.Empty, pagingTimeout.Token);

            bool removeBetweenPages = false;
            var pagingSource = new ObservedDirectoryPageSource(new MirrorPulseAdapterDirectoryPageSource(supervisor), (path, cursor) =>
            {
                if (!removeBetweenPages || path != "paged" || !cursor.IsEmpty) return;
                removeBetweenPages = false;
                File.Delete(Path.Combine(pageDirectory, "file-000.txt"));
            });
            var applied = new List<CloudRemoteChangeBatch>();
            await using var poller = new MirrorPulseActiveRemotePoller(pagingSource, [instance], [registration], (_, batch, _) =>
            {
                applied.Add(batch);
                return ValueTask.FromResult(new MirrorPulseRemotePollApplyOutcome(true, batch.FinalCursor));
            }, pageSize: 32);
            Assert.IsFalse(await poller.PollOnceAsync(instance.InstanceId, pagingTimeout.Token));
            removeBetweenPages = true;
            await Assert.ThrowsExactlyAsync<IOException>(() => poller.PollOnceAsync(instance.InstanceId, pagingTimeout.Token).AsTask());
            Assert.IsEmpty(applied);
            Assert.IsTrue(await poller.PollOnceAsync(instance.InstanceId, pagingTimeout.Token));
            var deletion = applied.Single().Changes.Single(change => change.Kind == CloudRemoteChangeKind.Delete);
            Assert.AreEqual(registration.DirectoryName + "\\paged\\file-000.txt", deletion.RelativePath);
            Assert.IsTrue(File.Exists(Path.Combine(pageDirectory, "file-032.txt")));

            using var reconnectTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var original = supervisor.ReadConnection(instance.InstanceId);
            var peer = supervisor.ReadConnection(secondInstance.InstanceId);
            Assert.IsNotNull(original);
            Assert.IsNotNull(peer);
            Assert.AreNotEqual(peer.ProcessId, original.ProcessId);
            using var stoppedWorker = Process.GetProcessById(original.ProcessId);
            stoppedWorker.Kill();
            await stoppedWorker.WaitForExitAsync(reconnectTimeout.Token);
            MirrorPulseWorkerConnection? replacement;
            do
            {
                replacement = supervisor.ReadConnection(instance.InstanceId);
                if (replacement is not null && replacement.SessionId != original.SessionId) break;
                await Task.Delay(50, reconnectTimeout.Token);
            } while (true);

            Assert.AreNotEqual(original.ProcessId, replacement.ProcessId);
            Assert.AreEqual(original.InstallId, replacement.InstallId);
            Assert.AreEqual(peer, supervisor.ReadConnection(secondInstance.InstanceId));
            Assert.IsNotNull(await supervisor.StatAsync(new(instance.InstanceId, "note.txt", registration.UniquenessKey), reconnectTimeout.Token));
            Assert.IsNotNull(await supervisor.StatAsync(new(secondInstance.InstanceId, "second.txt", secondRegistration.UniquenessKey), reconnectTimeout.Token));

            // Exhaust the same deployment's budget. A sibling sharing this package must
            // keep serving requests throughout the hold and explicit recovery.
            for (int crash = 2; crash <= 4; crash++)
            {
                var before = supervisor.ReadConnection(instance.InstanceId);
                Assert.IsNotNull(before);
                using var process = Process.GetProcessById(before.ProcessId);
                process.Kill();
                await process.WaitForExitAsync(reconnectTimeout.Token);
                while (!supervisor.IsQuarantined(instance.InstanceId) &&
                    (supervisor.ReadConnection(instance.InstanceId) is not { } next || next.SessionId == before.SessionId))
                    await Task.Delay(50, reconnectTimeout.Token);
                Assert.AreEqual(crash == 4, supervisor.IsQuarantined(instance.InstanceId));
                Assert.AreEqual(peer, supervisor.ReadConnection(secondInstance.InstanceId));
            }
            Assert.IsNull(supervisor.ReadConnection(instance.InstanceId));
            await supervisor.StopInstanceAsync(instance.InstanceId, reconnectTimeout.Token);
            await catalog.SetInstanceEnabledAsync(instance.InstanceId, false);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                supervisor.StartInstanceAsync(instance.InstanceId, true, reconnectTimeout.Token));
            await catalog.SetInstanceEnabledAsync(instance.InstanceId, true);
            await supervisor.StartInstanceAsync(instance.InstanceId, false, reconnectTimeout.Token);
            Assert.IsTrue(supervisor.IsQuarantined(instance.InstanceId));
            Assert.IsNull(supervisor.ReadConnection(instance.InstanceId));
            await supervisor.StartInstanceAsync(instance.InstanceId, true, reconnectTimeout.Token);
            while (!supervisor.IsConnected(instance.InstanceId)) await Task.Delay(50, reconnectTimeout.Token);
            Assert.IsFalse(supervisor.IsQuarantined(instance.InstanceId));
            Assert.AreEqual(peer, supervisor.ReadConnection(secondInstance.InstanceId));
            Assert.IsNotNull(await supervisor.StatAsync(new(instance.InstanceId, "note.txt", registration.UniquenessKey), reconnectTimeout.Token));

            await using var stalled = new InterruptedUpload(upload);
            Guid uploadId = Guid.NewGuid();
            var pending = new MirrorPulseWorkerUploadRequest(instance.InstanceId, "resumed.txt", null,
                stalled, upload.Length, OperationId: uploadId, RootKey: registration.UniquenessKey);
            var running = supervisor.UploadAsync(pending, reconnectTimeout.Token).AsTask();
            await stalled.Started.Task.WaitAsync(reconnectTimeout.Token);
            await catalog.SetInstanceEnabledAsync(instance.InstanceId, false);
            await supervisor.StopInstanceAsync(instance.InstanceId, reconnectTimeout.Token);
            await Assert.ThrowsExactlyAsync<AdapterWorkerOperationException>(() => running);
            Assert.IsFalse(File.Exists(Path.Combine(sourceDirectory, "resumed.txt")));
            Assert.IsNull(supervisor.ReadConnection(instance.InstanceId));
            await Assert.ThrowsExactlyAsync<AdapterWorkerOperationException>(() =>
                supervisor.UploadAsync(pending, reconnectTimeout.Token).AsTask());
            await catalog.SetInstanceEnabledAsync(instance.InstanceId, true);
            await supervisor.StartInstanceAsync(instance.InstanceId, false, reconnectTimeout.Token);
            while (!supervisor.IsConnected(instance.InstanceId)) await Task.Delay(50, reconnectTimeout.Token);
            await using var retryContent = new MemoryStream(upload, writable: false);
            await supervisor.UploadAsync(pending with { Content = retryContent }, reconnectTimeout.Token);
            CollectionAssert.AreEqual(upload, await File.ReadAllBytesAsync(Path.Combine(sourceDirectory, "resumed.txt")));
            Assert.AreEqual(peer, supervisor.ReadConnection(secondInstance.InstanceId));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private sealed class InterruptedUpload(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    private sealed class ObservedDirectoryPageSource(IMirrorPulseDirectoryPageSource source, Action<string, ReadOnlyMemory<byte>> afterRead)
        : IMirrorPulseDirectoryPageSource
    {
        public ValueTask<CloudRemoteDirectoryPage> ReadPageAsync(InstanceId instance, string path,
            ReadOnlyMemory<byte> cursor, int pageSize, CancellationToken token) =>
            source.ReadPageAsync(instance, path, cursor, pageSize, token);

        public async ValueTask<CloudRemoteDirectoryPage> ReadPageAsync(InstanceId instance, string root, string path,
            ReadOnlyMemory<byte> cursor, int pageSize, CancellationToken token)
        {
            var page = await source.ReadPageAsync(instance, root, path, cursor, pageSize, token);
            afterRead(path, cursor);
            return page;
        }
    }
}
