using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using CfSharp;
using MirrorPulse.CloudFiles.CfSharp;
using MirrorPulse.Core.CloudFiles;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.State;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class SignedSmbHostProcessTests
{
    [TestMethod]
    [TestCategory("OfficialPackages")]
    public async Task SignedSmbReleaseListsReadsAndConditionallyUploadsThroughHostAndCfSharp()
    {
        string? aggregateDirectory = Environment.GetEnvironmentVariable("MIRRORPULSE_OFFICIAL_AGGREGATE");
        string? share = Environment.GetEnvironmentVariable("MIRRORPULSE_SMB_TEST_SHARE");
        string? backingDirectory = Environment.GetEnvironmentVariable("MIRRORPULSE_SMB_TEST_BACKING");
        if (string.IsNullOrWhiteSpace(aggregateDirectory) || string.IsNullOrWhiteSpace(share) ||
            string.IsNullOrWhiteSpace(backingDirectory))
        {
            Assert.Inconclusive("Requires the OfficialPackages test environment; run the dedicated verification gate.");
        }

        string backingRoot = Path.GetFullPath(backingDirectory);
        string name = $"instance-{Guid.NewGuid():N}";
        string source = Path.GetFullPath(Path.Combine(backingRoot, name));
        string prefix = backingRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!source.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The SMB test directory escaped its backing root.");
        }

        string networkPath = Path.Combine(share, name);
        string root = Path.Combine(Path.GetTempPath(), "MirrorPulse-signed-smb", Guid.NewGuid().ToString("N"));
        var paths = new MirrorPulseStoragePaths(Path.Combine(root, "sync"), Path.Combine(root, "data"));
        byte[] original = Encoding.UTF8.GetBytes("signed SMB content");
        Directory.CreateDirectory(source);
        await File.WriteAllBytesAsync(Path.Combine(source, "note.txt"), original);
        try
        {
            using JsonDocument manifest = JsonDocument.Parse(await File.ReadAllTextAsync(
                Path.Combine(aggregateDirectory, "official-adapters.manifest.json")));
            JsonElement smb = manifest.RootElement.EnumerateArray().Single(item =>
                item.GetProperty("adapterId").GetString() == "com.mirrorpulse.adapter.smb");
            string packageDirectory = Path.Combine(aggregateDirectory, "com.mirrorpulse.adapter.smb");
            await using var catalog = await MirrorPulseProductCatalog.OpenAsync(paths);
            InstalledAdapter installation = await catalog.InstallSignedAdapterAsync(
                Path.Combine(packageDirectory, smb.GetProperty("package").GetString()!),
                Path.Combine(packageDirectory, smb.GetProperty("signature").GetString()!),
                Path.Combine(root, "installed"), RuntimeInformation.ProcessArchitecture switch
                {
                    Architecture.Arm64 => "win-arm64",
                    Architecture.X64 => "win-x64",
                    _ => throw new PlatformNotSupportedException()
                });
            AdapterInstance instance = await catalog.CreateInstanceAsync(installation.InstallId,
                "SMB fixture", new Dictionary<string, string> { ["networkPath"] = networkPath },
                [], Path.Combine(root, "cache", "files"), Path.Combine(root, "cache", "transfers"));
            MirrorPulseAdapterTopology topology = await catalog.ReadAdapterTopologyAsync();
            string rootKey = topology.Roots.Single(binding => binding.InstanceId == instance.InstanceId).UniquenessKey;
            string diagnostics = Path.Combine(root, "diagnostics");
            await using var supervisor = new AdapterInstanceProcessSupervisor(catalog,
                new FixedCredentialStore("unused", string.Empty), diagnosticsDirectory: diagnostics);
            await supervisor.StartAsync(topology);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (true)
            {
                MirrorPulseInstanceRuntimeState? state = await catalog.ReadInstanceRuntimeStateAsync(
                    instance.InstanceId, timeout.Token);
                if (state?.Phase == "Connected")
                {
                    break;
                }

                if (state?.Phase is "Worker failed" or "Worker error")
                {
                    Assert.Fail($"The signed SMB Worker failed: {state.LastErrorCode}. " +
                        await WorkerFailureTestDiagnostics.ReadAsync(diagnostics));
                }

                await Task.Delay(50, timeout.Token);
            }

            var router = new MirrorPulseRootRouter(paths.SyncRootPath, topology.Roots);
            var provider = new MirrorPulseDemandProvider(router, supervisor,
                new MirrorPulseAdapterDirectoryPageSource(supervisor));
            CloudProviderDirectoryPage top = await provider.FetchChildrenAsync(paths.SyncRootPath,
                ReadOnlyMemory<byte>.Empty, null, timeout.Token);
            CloudPlaceholderSpec adapterRoot = top.Children.Single();
            CloudProviderDirectoryPage page = await provider.FetchChildrenAsync(
                Path.Combine(paths.SyncRootPath, adapterRoot.Name), adapterRoot.Identity.Encode(),
                null, timeout.Token);
            CloudFilePlaceholderSpec note = page.Children.OfType<CloudFilePlaceholderSpec>()
                .Single(item => item.Name == "note.txt");
            Assert.AreEqual(original.LongLength, note.Length);
            string filePath = Path.Combine(paths.SyncRootPath, adapterRoot.Name, note.Name);
            await using Stream read = await provider.OpenReadAsync(filePath, note.Identity.Encode(),
                note.Length, 1, 3, timeout.Token);
            read.Seek(1, SeekOrigin.Begin);
            byte[] range = new byte[3];
            await read.ReadExactlyAsync(range, timeout.Token);
            CollectionAssert.AreEqual(original.AsSpan(1, 3).ToArray(), range);

            string revision = (await supervisor.StatAsync(new MirrorPulseWorkerStatRequest(
                instance.InstanceId, "note.txt", rootKey), timeout.Token))!;
            Assert.AreEqual(note.Identity.RemoteRevision, revision);
            byte[] replacement = Encoding.UTF8.GetBytes("updated SMB content");
            string acceptedRevision;
            await using (var content = new MemoryStream(replacement, writable: false))
            {
                acceptedRevision = await supervisor.UploadAsync(new MirrorPulseWorkerUploadRequest(
                    instance.InstanceId, "note.txt", revision, content, replacement.Length, RootKey: rootKey), timeout.Token);
                Assert.IsFalse(string.IsNullOrWhiteSpace(acceptedRevision));
            }

            CollectionAssert.AreEqual(replacement, await File.ReadAllBytesAsync(
                Path.Combine(source, "note.txt"), timeout.Token));

            string notePath = Path.Combine(source, "note.txt");
            DateTime writeTime = File.GetLastWriteTimeUtc(notePath);
            byte[] changed = replacement.ToArray();
            changed[0] ^= 0xff;
            await File.WriteAllBytesAsync(notePath, changed, timeout.Token);
            File.SetLastWriteTimeUtc(notePath, writeTime);
            Assert.AreEqual(writeTime, File.GetLastWriteTimeUtc(notePath));
            Assert.AreEqual(replacement.LongLength, new FileInfo(notePath).Length);
            Assert.AreNotEqual(acceptedRevision, await supervisor.StatAsync(new(instance.InstanceId, "note.txt", rootKey), timeout.Token));
            await using var staleSameTimestamp = new MemoryStream(replacement, writable: false);
            await Assert.ThrowsExactlyAsync<MirrorPulseWorkerMutationConflictException>(async () => await supervisor.UploadAsync(
                new(instance.InstanceId, "note.txt", acceptedRevision, staleSameTimestamp, replacement.LongLength,
                    Guid.NewGuid(), RootKey: rootKey), timeout.Token));
            CollectionAssert.AreEqual(changed, await File.ReadAllBytesAsync(notePath, timeout.Token));

            // An offline session cannot serve cached remote data. A new session must see the changed version.
            await supervisor.StopInstanceAsync(instance.InstanceId, timeout.Token);
            var request = new MirrorPulseWorkerReadRangeRequest(instance.InstanceId, "note.txt", default,
                0, changed.LongLength, rootKey);
            var offline = await Assert.ThrowsExactlyAsync<AdapterWorkerOperationException>(() =>
                supervisor.ReadRangeAsync(request, timeout.Token).AsTask());
            Assert.AreEqual("Offline", offline.FailureCode);
            await supervisor.StartInstanceAsync(instance.InstanceId, retry: false, timeout.Token);
            while (supervisor.ReadConnection(instance.InstanceId) is null)
                await Task.Delay(50, timeout.Token);
            await using var recovered = await supervisor.ReadRangeAsync(request, timeout.Token);
            byte[] observed = new byte[changed.Length];
            await recovered.ReadExactlyAsync(observed, timeout.Token);
            CollectionAssert.AreEqual(changed, observed);
            Assert.AreNotEqual(acceptedRevision, await supervisor.StatAsync(
                new(instance.InstanceId, "note.txt", rootKey), timeout.Token));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }

            if (Directory.Exists(source))
            {
                Directory.Delete(source, recursive: true);
            }
        }
    }
}
