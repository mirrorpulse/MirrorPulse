using System.Security.AccessControl;
using System.Security.Principal;
using CfSharp;
using MirrorPulse.CloudFiles.CfSharp;
using MirrorPulse.Core.CloudFiles;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp.Tests;

public sealed partial class MirrorPulseWindowsNamespacePermissionLeaseTests
{
    [TestMethod]
    public void OriginalBeforeReuseRequiresOneOrderedSameRootRenameAndDistinctSuccessor()
    {
        var create = new MirrorPulseWorkerChangeCommand(Guid.NewGuid(), 1, new(Guid.NewGuid()), "root",
            MirrorPulseWorkerChangeKind.Create, "draft", null, null, false, Guid.NewGuid(), DateTimeOffset.UtcNow);
        var move = create with
        {
            OperationId = Guid.NewGuid(),
            Sequence = 3,
            Kind = MirrorPulseWorkerChangeKind.Move,
            PreviousRelativePath = "draft",
            RelativePath = "final"
        };
        var write = create with
        {
            OperationId = Guid.NewGuid(),
            Sequence = 5,
            Kind = MirrorPulseWorkerChangeKind.ContentUpdate,
            RelativePath = "final"
        };
        var reuse = create with { OperationId = Guid.NewGuid(), Sequence = 9, ItemId = null };
        Assert.AreEqual(move, MirrorPulseJournalUploadPump.OriginalBeforeReuse([create, move, write, reuse]));
        Assert.AreEqual(move, MirrorPulseJournalUploadPump.OriginalBeforeReuse([create, move, reuse with { ItemId = Guid.NewGuid() }]));
        Assert.IsNull(MirrorPulseJournalUploadPump.OriginalBeforeReuse([create, move, reuse with { ItemId = create.ItemId }]));
        Assert.IsNull(MirrorPulseJournalUploadPump.OriginalBeforeReuse([create, move, write with { ItemId = null }, reuse]));
        Assert.IsNull(MirrorPulseJournalUploadPump.OriginalBeforeReuse([create, move with { RootKey = "other" }, reuse]));
        Assert.IsNull(MirrorPulseJournalUploadPump.OriginalBeforeReuse([create, move, reuse with { Sequence = 2 }]));
        Assert.IsNull(MirrorPulseJournalUploadPump.OriginalBeforeReuse([create, move, write with { Kind = MirrorPulseWorkerChangeKind.Delete }, reuse]));
    }

    [TestMethod]
    public void EditorCanOmitOnlyTheAutomaticInheritanceCompletionFlag()
    {
        const string inherited = "D:AI(A;ID;FA;;;SY)(A;ID;FR;;;BU)";
        Assert.IsTrue(MirrorPulseWindowsNamespaceInheritance.MatchesDiscoveredFile(inherited, "D:(A;ID;FA;;;SY)(A;ID;FR;;;BU)"));
        foreach (string other in new[]
        {
            "D:P(A;ID;FA;;;SY)(A;ID;FR;;;BU)", "D:(A;;FA;;;SY)(A;ID;FR;;;BU)",
            "D:(A;ID;FA;;;SY)(A;ID;FA;;;BU)", "D:(A;ID;FA;;;SY)(A;ID;FR;;;BA)",
            "D:(A;ID;FR;;;BU)(A;ID;FA;;;SY)", "D:(A;ID;FA;;;SY)"
        })
            Assert.IsFalse(MirrorPulseWindowsNamespaceInheritance.MatchesDiscoveredFile(inherited, other), other);
    }

    [TestMethod]
    [DataRow("registration")]
    [DataRow("create")]
    [DataRow("rename")]
    [DataRow("reuse")]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    public async Task NativeDiscoveryRetainsTheOriginalFileAcrossRestartAndRejectsRemoteCollisions(string scenario)
    {
        if (Environment.GetEnvironmentVariable("MIRRORPULSE_NATIVE_TEST") != "1")
            Assert.Inconclusive("Requires the disposable NativeCloudFiles verification environment.");
        MirrorPulseNamespaceExecutionSessionTests.AssertExpectedArchitecture();
        string directory = Path.Combine(Path.GetTempPath(), "MirrorPulse-native-tests", Guid.NewGuid().ToString("N"));
        var paths = new MirrorPulseStoragePaths(Path.Combine(directory, "sync"), Path.Combine(directory, "data"));
        var registry = new CfSharpMirrorPulseCloudRootRegistry();
        var root = AdapterRootRegistrationMapper.Map(AdapterId.Parse("example.controlled-creation"), InstanceId.New(),
            new AdapterRootDefinition("docs", "Docs", "Docs", false), RootRegistrationState.Active, identityScope: RootIdentityScope.InstanceRoot);
        var router = new MirrorPulseRootRouter(paths.SyncRootPath, [root]);
        using WindowsIdentity caller = WindowsIdentity.GetCurrent();
        await using var role = new MirrorPulseNamespaceExecutionSession();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var source = new ProtectedPermissionNoSourceProvider();
        var originals = new List<MirrorPulseNamespacePermissionPreparation>();
        var members = new Dictionary<Guid, MirrorPulseNamespaceMemberRegistration>();
        try
        {
            registry.Register(new(paths.SyncRootPath, "0.1.0", Guid.NewGuid(), [7, 8, 9]));
            await File.WriteAllTextAsync(Path.Combine(directory, ".mp-permission-fixture"), string.Empty, deadline.Token);
            for (int owner = 0; owner < 2; owner++)
            {
                await using var actor = new MirrorPulseNamespaceActor();
                var state = new MirrorPulseCfSharpStateSession(paths);
                await using var fileSystem = new MirrorPulseCloudFileSystemBuilder(paths).WithStateStore(state).WithContentProvider(source).Build();
                await role.RunNamespaceOperationAsync(async () => await fileSystem.StartAsync(deadline.Token));
                await using var catalog = await MirrorPulseProductCatalog.OpenAsync(paths, deadline.Token);
                if (owner == 0)
                {
                    Directory.CreateDirectory(fileSystem.GetDirectory("Docs").FullPath);
                    await File.WriteAllBytesAsync(fileSystem.GetFile("Docs/original.bin").FullPath, [1, 2, 3], deadline.Token);
                    await PrepareAcceptedIdentityOriginalsAsync(fileSystem, catalog, router, role, caller.User!, originals, deadline.Token);
                    await SaveAcceptedIdentityFixtureTopologyAsync(catalog, root, deadline.Token);
                }
                await using var guard = await MirrorPulseWindowsNamespacePermissionLease.OpenAsync(fileSystem.Root, router, deadline.Token);
                var coordinator = new MirrorPulseNamespaceCreationCoordinator(fileSystem, state, catalog, router, role, actor);
                if (owner == 0)
                {
                    await RegisterNativeOriginalMembersAsync(fileSystem, catalog, router, role, originals, members, actor, deadline.Token);
                    if (scenario != "registration")
                    {
                        var remote = new MirrorPulseFullRescanPolicyTests.DiskWorker(Path.Combine(directory, "source"));
                        await using var feed = fileSystem.CreateLocalChangeFeed(new() { BatchSize = 1 });
                        await feed.StartAsync(deadline.Token);
                        var original = fileSystem.GetFile("Docs/新建 文本文档.txt");
                        var target = fileSystem.GetFile("Docs/explorer.bin");
                        await role.RunNamespaceOperationAsync(async () =>
                        {
                            if (scenario != "create")
                            {
                                await File.WriteAllBytesAsync(original.FullPath, [], deadline.Token);
                                await Task.Delay(500, deadline.Token);
                                File.Move(original.FullPath, target.FullPath);
                            }
                            await File.WriteAllBytesAsync(target.FullPath, [7, 8, 9], deadline.Token);
                            if (scenario == "reuse") await File.WriteAllBytesAsync(original.FullPath, [], deadline.Token);
                        });
                        await Task.Delay(900, deadline.Token);
                        var completion = new MirrorPulseJournalUploadCompletion(feed, state,
                            new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5)));
                        await using var pump = new MirrorPulseJournalUploadPump(feed, router, catalog, remote, remote, state,
                            paths.SyncRootPath, paths.DataRootPath, _ => true, completion, mutations: remote, ranges: remote,
                            directories: remote, fileSystem: fileSystem, namespaceActor: actor, namespaceExecution: role);
                        await pump.StartAsync(deadline.Token);
                        string destination = remote.PathFor(root.InstanceId, "explorer.bin");
                        int count = scenario == "reuse" ? 2 : 1;
                        int TestUploads() => remote.Writes.Count(row => row.Name != "original.bin");
                        bool settled = false;
                        for (int i = 0; i < 60; i++)
                        {
                            await Task.Delay(200, deadline.Token);
                            if (TestUploads() == count &&
                                (await target.InspectAsync(deadline.Token)).SynchronizationState == CloudSynchronizationState.InSync &&
                                (scenario != "reuse" ||
                                    (await original.InspectAsync(deadline.Token)).SynchronizationState == CloudSynchronizationState.InSync &&
                                    (await ReadRecursiveJournalOriginalsAsync(state.OpenStore, deadline.Token)).Count == 0))
                            {
                                settled = true;
                                break;
                            }
                        }
                        if (!settled)
                        {
                            foreach (var probe in scenario == "reuse" ? new[] { target, original } : new[] { target })
                            {
                                var snapshot = await probe.InspectAsync(deadline.Token);
                                TestContext.WriteLine($"Local {probe.RelativePath}: {snapshot.ItemId} {snapshot.SynchronizationState} placeholder={snapshot.IsPlaceholder} bytes={snapshot.Length} binding={snapshot.LocalFileId}");
                            }
                            foreach (var write in remote.Writes)
                            {
                                if (write.Operation is not { } operation) continue;
                                var mutation = await catalog.ReadMutationAsync(operation, deadline.Token);
                                var receipt = await catalog.ReadContentConfirmationReceiptAsync(operation, deadline.Token);
                                TestContext.WriteLine($"Upload {write.Name}: {mutation?.State} confirmed={receipt?.MayAcknowledge}");
                            }
                            var blocked = await catalog.ReadBlockedLocalOperationsAsync(deadline.Token);
                            var journal = await ReadRecursiveJournalOriginalsAsync(state.OpenStore, deadline.Token);
                            TestContext.WriteLine($"Writes: {string.Join(",", remote.Writes.Select(w => w.Name))}");
                            TestContext.WriteLine($"Blocked: {string.Join(",", blocked.Select(b => $"{b.RelativePath}:{b.Reason}"))}");
                            TestContext.WriteLine($"Journal: {string.Join(",", journal.Values.Select(r => $"{r.Sequence}:{r.Kind}:{r.ItemId}"))}");
                            foreach (var log in Directory.EnumerateFiles(paths.DataRootPath, "*.jsonl", SearchOption.AllDirectories))
                                foreach (var line in File.ReadLines(log).TakeLast(3)) TestContext.WriteLine(line);
                        }
                        TestContext.WriteLine($"FANOUT tested={TestUploads()} fixture={remote.Writes.Count(row => row.Name == "original.bin")}");
                        Assert.AreEqual(count, TestUploads());
                        Assert.AreEqual(CloudSynchronizationState.InSync, (await target.InspectAsync(deadline.Token)).SynchronizationState);
                        CollectionAssert.AreEqual(new byte[] { 7, 8, 9 }, await File.ReadAllBytesAsync(destination, deadline.Token));
                        if (scenario == "reuse")
                        {
                            Assert.AreEqual(0L, new FileInfo(remote.PathFor(root.InstanceId, "新建 文本文档.txt")).Length);
                            var moved = await target.InspectAsync(deadline.Token);
                            var successor = await original.InspectAsync(deadline.Token);
                            Assert.IsNotNull(moved.ItemId);
                            Assert.IsNotNull(successor.ItemId);
                            Assert.AreNotEqual(moved.ItemId, successor.ItemId);
                            Assert.IsNotNull(moved.LocalBinding);
                            Assert.IsNotNull(successor.LocalBinding);
                            Assert.AreNotEqual(moved.LocalBinding, successor.LocalBinding);
                            Assert.IsEmpty(await ReadRecursiveJournalOriginalsAsync(state.OpenStore, deadline.Token));
                            Assert.AreEqual(CloudSynchronizationState.InSync, successor.SynchronizationState);
                        }
                        continue;
                    }
                    var file = fileSystem.GetFile("Docs/explorer.bin");
                    await role.RunNamespaceOperationAsync(async () =>
                        await File.WriteAllBytesAsync(file.FullPath, [7, 8, 9], deadline.Token));
                    var before = await file.InspectAsync(deadline.Token);
                    Assert.IsNotNull(before.LocalBinding);
                    var acl = new FileInfo(file.FullPath).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);
                    Assert.IsFalse(await coordinator.TryDiscoverAsync("Docs/explorer.bin", before.LocalBinding, null,
                        new DiscoverySource("occupied"), deadline.Token));
                    Assert.IsFalse((await file.InspectAsync(deadline.Token)).IsPlaceholder);
                    Assert.IsTrue(await coordinator.TryDiscoverAsync("Docs/explorer.bin", before.LocalBinding, null,
                        new DiscoverySource(null), deadline.Token));
                    var after = await file.InspectAsync(deadline.Token);
                    Assert.IsTrue(after.IsPlaceholder);
                    Assert.AreEqual(before.LocalBinding, after.LocalBinding);
                    Assert.AreEqual(CloudSynchronizationState.NotInSync, after.SynchronizationState);
                    Assert.AreEqual(acl, new FileInfo(file.FullPath).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access));
                }
                var inspector = new MirrorPulseNamespaceMemberInspector(fileSystem, catalog, router, role, actor);
                var verified = await inspector.InspectAsync("Docs/explorer.bin", false, deadline.Token);
                Assert.IsNotNull(verified.NativeItemId);
                CollectionAssert.AreEqual(new byte[] { 7, 8, 9 }, await File.ReadAllBytesAsync(fileSystem.GetFile("Docs/explorer.bin").FullPath, deadline.Token));
            }
        }
        finally
        {
            registry.Unregister(paths.SyncRootPath);
            RestoreSourceContextFixtureForCleanup(directory, paths.SyncRootPath, caller.User!);
            DeleteFixture(directory);
        }
    }

    private sealed class DiscoverySource(string? revision) : IMirrorPulseWorkerStatTransport
    {
        public ValueTask<string?> StatAsync(MirrorPulseWorkerStatRequest request, CancellationToken cancellationToken) =>
            ValueTask.FromResult(revision);
    }
}
