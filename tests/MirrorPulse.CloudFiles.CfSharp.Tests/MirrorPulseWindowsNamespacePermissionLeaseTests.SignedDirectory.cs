using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using CfSharp;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Conflicts;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.Security;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp.Tests;

public sealed partial class MirrorPulseWindowsNamespacePermissionLeaseTests
{
    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles"), TestCategory("SignedPostMove")]
    public async Task SignedDirectoryDecisionPreservesBothTreesAndReplaysOffline()
    {
        string? package = Environment.GetEnvironmentVariable("MP_SIGNED_LOCAL_PACKAGE");
        if (Environment.GetEnvironmentVariable("MIRRORPULSE_NATIVE_TEST") != "1" || string.IsNullOrWhiteSpace(package))
            Assert.Inconclusive("Requires the disposable native environment and an official signed Local package.");
        MirrorPulseNamespaceExecutionSessionTests.AssertExpectedArchitecture();
        string directory = Path.Combine(Path.GetTempPath(), "MirrorPulse-native-tests", Guid.NewGuid().ToString("N"));
        var paths = new MirrorPulseStoragePaths(Path.Combine(directory, "sync"), Path.Combine(directory, "data"));
        string source = Path.Combine(directory, "source");
        byte[] localBytes = "resident local"u8.ToArray();
        byte[] remoteBytes = "signed remote"u8.ToArray();
        using var caller = WindowsIdentity.GetCurrent();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var token = deadline.Token;
        var registry = new CfSharpMirrorPulseCloudRootRegistry();
        bool registered = false;
        string destination = Path.Combine(directory, "both.zip");
        var commandId = Guid.NewGuid();
        var conflictId = Guid.NewGuid();
        try
        {
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(Path.Combine(source, "pair", "empty"));
            await File.WriteAllBytesAsync(Path.Combine(source, "pair", "nested.bin"), remoteBytes, token);
            await File.WriteAllTextAsync(Path.Combine(directory, ".mp-permission-fixture"), string.Empty, token);
            await using (var catalog = await MirrorPulseProductCatalog.OpenAsync(paths, token))
            {
                string runtime = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64";
                var installed = await catalog.InstallSignedAdapterAsync(package!, package! + ".signature.json",
                    Path.Combine(directory, "installed"), runtime, cancellationToken: token);
                Assert.AreEqual("com.mirrorpulse.adapter.local", installed.AdapterId.Value);
                Assert.IsTrue(installed.IsSigned); Assert.AreEqual(2, installed.Manifest.Protocol.Minimum);
                Assert.AreEqual(2, installed.Manifest.Protocol.Maximum);
                string rootKey = installed.Manifest.RootDefinitions.Single().Key;
                var instance = await catalog.CreateInstanceAsync(installed.InstallId, "Docs",
                    new Dictionary<string, string> { ["sourceDirectory"] = source }, [],
                    Path.Combine(directory, "cache", "files"), Path.Combine(directory, "cache", "transfers"),
                    rootLabels: new Dictionary<string, string> { [rootKey] = "Docs" }, cancellationToken: token);
                var topology = await catalog.ReadAdapterTopologyAsync(token);
                var root = topology.Roots.Single();
                Assert.AreEqual("Docs", root.DirectoryName);
                var router = new MirrorPulseRootRouter(paths.SyncRootPath, topology.Roots);
                await using var supervisor = new AdapterInstanceProcessSupervisor(catalog, new WindowsCredentialManagerStore());
                await supervisor.StartAsync(topology);
                while ((await catalog.ReadInstanceRuntimeStateAsync(instance.InstanceId, token))?.Phase != "Connected")
                    await Task.Delay(25, token);
                registry.Register(new(paths.SyncRootPath, "0.1.0", Guid.NewGuid(), [4, 8, 14])); registered = true;
                var state = new MirrorPulseCfSharpStateSession(paths);
                var provider = new ProtectedPermissionNoSourceProvider();
                await using var fileSystem = new MirrorPulseCloudFileSystemBuilder(paths).WithStateStore(state).WithContentProvider(provider).Build();
                await using var role = new MirrorPulseNamespaceExecutionSession();
                await using var actor = new MirrorPulseNamespaceActor();
                await using var scheduler = new MirrorPulseInstanceScheduler();
                await using var work = new MirrorPulseNamespaceWorkAdmission([root.RootId]);
                await role.RunNamespaceOperationAsync(() => fileSystem.StartAsync(token).AsTask());
                var local = Path.Combine(paths.SyncRootPath, "Docs", "pair");
                Directory.CreateDirectory(Path.Combine(local, "empty"));
                await File.WriteAllBytesAsync(Path.Combine(local, "nested.bin"), localBytes, token);
                var version = await supervisor.StatAsync(new(instance.InstanceId, "pair", root.UniquenessKey), token);
                Assert.IsFalse(string.IsNullOrWhiteSpace(version));
                var conflict = new MirrorPulseConflictRecord(conflictId, instance.InstanceId, Guid.NewGuid().ToString("D"),
                    "Docs/pair", MirrorPulseConflictReason.PathCollision, MirrorPulseVersionComparison.Diverged, null, version, DateTimeOffset.UtcNow);
                await catalog.SaveUploadConflictAsync(conflict, token);
                await using var feed = fileSystem.CreateLocalChangeFeed(new() { BatchSize = 1 });
                await feed.StartAsync(token);
                var actions = new MirrorPulseUploadConflictActions(catalog, state, feed, new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5)),
                    paths, router, supervisor, scheduler: scheduler, fileSystem: fileSystem, namespaceActor: actor,
                    namespaceExecution: role, stats: supervisor, remoteRanges: supervisor, remoteDirectories: supervisor);
                var request = new ConflictRequest(commandId, conflictId, MirrorPulseConflictAction.KeepBoth, MirrorPulseConflictPreservedSide.Remote, destination);
                await using var executor = new ConflictCommandExecutor(catalog, async (intent, stop) =>
                {
                    await using var admission = await actions.RetainRootAsync(conflictId, request.Action, stop);
                    var retained = await actions.ApplyRetainedAsync(admission, request.Action, intent, stop);
                    return new(retained.ResolutionId, conflictId, "failed", retained.PreservedPath, "DirectoryPreservedDecisionRequired");
                }, token);
                var result = await executor.SubmitAsync(request, token);
                Assert.AreEqual("DirectoryPreservedDecisionRequired", result.ErrorCode);
                Assert.AreEqual(destination, result.PreservedPath);
                Assert.AreEqual("preserved", (await catalog.ReadUserCommandAsync(commandId, token))!.State);
                Assert.AreEqual(conflict, await catalog.FindPendingConflictAsync(conflictId, token));
                CollectionAssert.AreEqual(localBytes, await File.ReadAllBytesAsync(Path.Combine(local, "nested.bin"), token));
                CollectionAssert.AreEqual(remoteBytes, await File.ReadAllBytesAsync(Path.Combine(source, "pair", "nested.bin"), token));
            }
            await using var reopened = await MirrorPulseProductCatalog.OpenAsync(paths, token);
            Assert.IsEmpty(await reopened.ReadConflictRecoveryPageAsync(0, token));
            Assert.AreEqual(destination, (await reopened.ReadConflictRequestAsync(commandId, token))!.PreservedPath);
            var original = await reopened.FindPendingConflictAsync(conflictId, token);
            Assert.IsNotNull(original);
            var store = new MirrorPulseConflictCopyStore(paths);
            var copy = await store.DescribeAsync(original, MirrorPulseConflictPreservedSide.Remote, commandId, token);
            Assert.IsNotNull(copy);
            await store.ExportAsync(original, MirrorPulseConflictPreservedSide.Remote, copy.Value.Path, destination, token);
            Assert.AreEqual(copy.Value.Manifest.Sha256, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(destination, token))));
            using var archive = ZipFile.OpenRead(destination);
            using var manifest = JsonDocument.Parse(archive.GetEntry("manifest.json")!.Open());
            Assert.AreEqual(commandId, manifest.RootElement.GetProperty("CommandId").GetGuid());
            Assert.AreEqual(conflictId, manifest.RootElement.GetProperty("ConflictId").GetGuid());
            foreach (var side in new[] { "local", "remote" })
            {
                Assert.IsNotNull(archive.GetEntry(side + "/empty/"));
                await using var input = archive.GetEntry(side + "/nested.bin")!.Open();
                CollectionAssert.AreEqual(SHA256.HashData(side == "local" ? localBytes : remoteBytes), await SHA256.HashDataAsync(input, token));
            }
            TestContext.WriteLine($"SignedDirectory {copy.Value.Manifest.Sha256}");
        }
        finally
        {
            if (registered) registry.Unregister(paths.SyncRootPath);
            RestoreSourceContextFixtureForCleanup(directory, paths.SyncRootPath, caller.User!);
            RestoreControlledCreationFixtureForCleanup(paths.SyncRootPath, caller.User!);
            DeleteFixture(directory);
        }
    }

}
