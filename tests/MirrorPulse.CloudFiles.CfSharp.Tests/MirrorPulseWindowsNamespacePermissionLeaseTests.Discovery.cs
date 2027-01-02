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
    [DataRow("project/data", "project/stage", "project/previous", 1)]
    [DataRow("旅行/文稿.md", "旅行/.swap", "旅行/bak", 3)]
    [DataRow("image.png", "render.cache", "saved.png", 32)]
    public void ReplacementUsesOrderedGenerationsRegardlessOfFileName(string name, string stage, string backup, int rounds)
    {
        var instance = InstanceId.New();
        var rows = new List<MirrorPulseWorkerChangeCommand>();
        Guid current = Guid.NewGuid();
        for (int i = 0; i < rounds; i++)
        {
            Guid next = Guid.NewGuid();
            Add(MirrorPulseWorkerChangeKind.Create, stage, next);
            Add(MirrorPulseWorkerChangeKind.ContentUpdate, stage, null);
            Add(MirrorPulseWorkerChangeKind.Move, backup, current, name);
            Add(MirrorPulseWorkerChangeKind.Move, name, next, stage);
            Add(MirrorPulseWorkerChangeKind.Delete, backup, current);
            current = next;
        }
        Assert.IsTrue(Plan(rows.ToArray()));
        var direct = rows.Where((_, i) => i % 5 is 0 or 1 or 3).ToArray();
        Assert.IsTrue(Plan(direct));
        Assert.IsFalse(Plan(direct.Skip(1).ToArray()));
        var reuse = new[] { rows[1], rows[3] with { ItemId = null } };
        Assert.IsFalse(Plan(reuse));
        Assert.IsTrue(MirrorPulseJournalUploadPump.TryPlanReplacement(reuse, [reuse[1]], out _, out var scratch, allowRetiredStage: true));
        Assert.IsTrue(scratch.SetEquals([stage]));
        var unrelated = reuse[0] with { RelativePath = "other/" + stage };
        Assert.IsFalse(MirrorPulseJournalUploadPump.TryPlanReplacement([unrelated, reuse[1]], [reuse[1]], out _, out _, allowRetiredStage: true));
        Assert.IsFalse(MirrorPulseJournalUploadPump.TryPlanReplacement([reuse[0], rows[3]], [rows[3]], out _, out _, allowRetiredStage: true));
        var mismatched = direct.ToArray();
        mismatched[^1] = mismatched[^1] with { ItemId = Guid.NewGuid() };
        Assert.IsFalse(Plan(mismatched));
        mismatched[^1] = direct[^1] with { PreviousRelativePath = "other/" + stage };
        Assert.IsFalse(Plan(mismatched));

        var allocated = new List<MirrorPulseWorkerChangeCommand>();
        Guid reservation = Guid.NewGuid();
        for (int i = 0; i < rounds; i++)
        {
            var group = rows.GetRange(i * 5, 5);
            allocated.AddRange(group.Take(2));
            if (i == 0) allocated.Add(group[0] with { RelativePath = backup, ItemId = reservation, OperationId = Guid.NewGuid() });
            allocated.Add(group[4] with { ItemId = reservation, OperationId = Guid.NewGuid() });
            allocated.Add(group[2] with { ItemId = null });
            allocated.Add(group[3] with { ItemId = null });
            allocated.Add(group[4] with { ItemId = reservation });
        }
        var reserved = allocated.Select((r, i) => r with { Sequence = i + 1 }).ToArray();
        Assert.IsTrue(Plan(reserved));
        Assert.IsFalse(Plan(reserved.SkipLast(1).ToArray()));
        reserved[3] = reserved[3] with { ItemId = Guid.NewGuid() };
        Assert.IsFalse(Plan(reserved));

        var early = rows.Select(r => r with { Sequence = r.Sequence + 1 }).ToArray();
        var write = rows[1] with { Sequence = 1, OperationId = Guid.NewGuid() };
        Assert.IsTrue(Plan([write, .. early]));
        Assert.IsFalse(Plan([write with { ItemId = Guid.NewGuid() }, .. early]));
        Assert.IsFalse(Plan([write with { RelativePath = stage + ".unrelated" }, .. early]));
        Assert.IsFalse(Plan(rows.Skip(1).ToArray()));
        Assert.IsFalse(Plan(rows.SkipLast(1).ToArray()));
        var invalid = rows.ToArray();
        invalid[2] = invalid[2] with { RelativePath = "other/backup" };
        invalid[4] = invalid[4] with { RelativePath = "other/backup" };
        Assert.IsFalse(Plan(invalid));
        invalid = rows.ToArray();
        invalid[3] = invalid[3] with { ItemId = Guid.NewGuid() };
        Assert.IsFalse(Plan(invalid));
        invalid = rows.ToArray();
        invalid[3] = invalid[3] with { PreviousRootKey = "other" };
        Assert.IsFalse(Plan(invalid));
        if (rounds > 1)
        {
            invalid = rows.ToArray();
            invalid[7] = invalid[7] with { ItemId = Guid.NewGuid() };
            invalid[9] = invalid[9] with { ItemId = invalid[7].ItemId };
            Assert.IsFalse(Plan(invalid));
            invalid = rows.ToArray();
            invalid[5] = invalid[5] with { ItemId = invalid[0].ItemId };
            invalid[8] = invalid[8] with { ItemId = invalid[0].ItemId };
            Assert.IsFalse(Plan(invalid));
            invalid[8] = invalid[8] with { ItemId = null };
            invalid[7] = invalid[7] with { ItemId = null };
            invalid[9] = invalid[9] with { ItemId = invalid[4].ItemId };
            Assert.IsTrue(Plan(invalid));
        }

        void Add(MirrorPulseWorkerChangeKind kind, string path, Guid? item, string? source = null) =>
            rows.Add(new(Guid.NewGuid(), rows.Count + 1, instance, "root", kind, path, null, source, false, item, DateTimeOffset.UtcNow));

        static bool Plan(MirrorPulseWorkerChangeCommand[] commands) =>
            MirrorPulseJournalUploadPump.TryPlanReplacement(commands,
                commands.Where(c => c.Kind == MirrorPulseWorkerChangeKind.Move).ToArray(), out _, out _);
    }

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
    [DataRow("editor")]
    [DataRow("editorInterrupted")]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    public async Task NativeDiscoveryRetainsTheOriginalFileAcrossRestartAndRejectsRemoteCollisions(string scenario)
    {
        if (Environment.GetEnvironmentVariable("MIRRORPULSE_NATIVE_TEST") != "1")
            Assert.Inconclusive("Requires the disposable NativeCloudFiles verification environment.");
        MirrorPulseNamespaceExecutionSessionTests.AssertExpectedArchitecture();
        bool editor = scenario is "editor" or "editorInterrupted";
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
                            if (scenario != "create" && !editor)
                            {
                                await File.WriteAllBytesAsync(original.FullPath, [], deadline.Token);
                                await Task.Delay(500, deadline.Token);
                                File.Move(original.FullPath, target.FullPath);
                            }
                            await File.WriteAllBytesAsync(target.FullPath, editor ? [1, 2, 3] : [7, 8, 9], deadline.Token);
                            if (scenario == "reuse") await File.WriteAllBytesAsync(original.FullPath, [], deadline.Token);
                        });
                        await Task.Delay(900, deadline.Token);
                        var completion = new MirrorPulseJournalUploadCompletion(feed, state,
                            new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5)));
                        int interruptions = 0;
                        await using var pump = new MirrorPulseJournalUploadPump(feed, router, catalog, remote, remote, state,
                            paths.SyncRootPath, paths.DataRootPath, _ => true, completion, mutations: remote, ranges: remote,
                            directories: remote, fileSystem: fileSystem, namespaceActor: actor, namespaceExecution: role)
                        {
                            AcceptanceCheckpoint = intent =>
                            {
                                if (scenario == "editorInterrupted" && intent.ExpectedRevision is not null &&
                                    intent.RelativePath == "explorer.bin" && Interlocked.Increment(ref interruptions) == 1)
                                    throw new IOException("Interrupted between durable acceptance and local confirmation.");
                            }
                        };
                        await pump.StartAsync(deadline.Token);
                        string destination = remote.PathFor(root.InstanceId, "explorer.bin");
                        int count = scenario == "reuse" ? 2 : 1;
                        int TestUploads() => remote.Writes.Count(row => row.Name != "original.bin");
                        bool settled = false;
                        for (int i = 0; i < 60; i++)
                        {
                            await Task.Delay(200, deadline.Token);
                            if (TestUploads() == count &&
                                (!editor || (await ReadRecursiveJournalOriginalsAsync(state.OpenStore, deadline.Token)).Count == 0) &&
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
                                TestContext.WriteLine($"Upload {write.Name}: {mutation?.State} confirmed={receipt?.MayAcknowledge} outcome={receipt?.Outcome} stage={receipt?.Stage} native={receipt?.NativeStage}");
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
                        CollectionAssert.AreEqual(editor ? new byte[] { 1, 2, 3 } : new byte[] { 7, 8, 9 }, await File.ReadAllBytesAsync(destination, deadline.Token));
                        if (editor)
                        {
                            Assert.IsTrue(settled);
                            var prior = (await target.InspectAsync(deadline.Token)).LocalBinding;
                            Assert.IsNotNull(prior);
                            await role.RunNamespaceOperationAsync(() =>
                            {
                                string stage = target.FullPath + ".stage";
                                string backup = target.FullPath + ".previous";
                                for (int pass = 0; pass < 3; pass++)
                                {
                                    File.WriteAllBytes(stage, pass == 2 ? [7, 8, 9] : [(byte)pass]);
                                    File.Move(target.FullPath, backup);
                                    File.Move(stage, target.FullPath);
                                    File.Delete(backup);
                                }
                                return Task.CompletedTask;
                            });
                            for (int attempt = 0; attempt < 60; attempt++)
                            {
                                await Task.Delay(200, deadline.Token);
                                if (TestUploads() == 2 && (await target.InspectAsync(deadline.Token)).SynchronizationState == CloudSynchronizationState.InSync &&
                                    (await ReadRecursiveJournalOriginalsAsync(state.OpenStore, deadline.Token)).Count == 0) break;
                            }
                            var saved = await target.InspectAsync(deadline.Token);
                            Assert.AreNotEqual(prior, saved.LocalBinding);
                            Assert.AreEqual(CloudSynchronizationState.InSync, saved.SynchronizationState);
                            Assert.IsEmpty(await ReadRecursiveJournalOriginalsAsync(state.OpenStore, deadline.Token));
                            Assert.AreEqual(scenario == "editorInterrupted" ? 1 : 0, interruptions);
                            Assert.AreEqual(2, TestUploads());
                            Assert.AreEqual(0, remote.Deletes);
                            CollectionAssert.AreEqual(new byte[] { 7, 8, 9 }, await File.ReadAllBytesAsync(destination, deadline.Token));
                        }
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
                if (scenario == "reuse" && owner == 1)
                {
                    // A truncate rewrite can turn a hydrated placeholder into an ordinary
                    // file while retaining the registered native object. Verify both paths.
                    var backend = new MirrorPulseFullRescanPolicyTests.DiskWorker(Path.Combine(directory, "source"));
                    var reopened = fileSystem.GetFile("Docs/explorer.bin");
                    var before = await reopened.InspectAsync(deadline.Token);
                    await using var rescanFeed = fileSystem.CreateLocalChangeFeed(new() { BatchSize = 1 });
                    await rescanFeed.StartAsync(deadline.Token);
                    var policy = new MirrorPulseFullRescanPolicy(fileSystem, rescanFeed, state, router, catalog,
                        backend, backend, _ => true, mutations: backend, ranges: backend, directories: backend,
                        namespaceActor: actor, namespaceExecution: role);
                    foreach (bool changed in new[] { false, true })
                    {
                        byte[] bytes = changed ? [3, 2, 1] : [7, 8, 9];
                        await role.RunNamespaceOperationAsync(() => File.WriteAllBytesAsync(reopened.FullPath, bytes, deadline.Token));
                        await policy.ReconcileAsync(deadline.Token);
                        var verifiedWrite = await reopened.InspectAsync(deadline.Token);
                        Assert.AreEqual(before.LocalBinding, verifiedWrite.LocalBinding);
                        Assert.AreEqual(before.ItemId, verifiedWrite.ItemId);
                        Assert.AreEqual(CloudSynchronizationState.InSync, verifiedWrite.SynchronizationState);
                        Assert.AreEqual(changed ? 1 : 0, backend.Writes.Count(write => write.Name == "explorer.bin"));
                        CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(
                            backend.PathFor(root.InstanceId, "explorer.bin"), deadline.Token));
                    }
                }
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
