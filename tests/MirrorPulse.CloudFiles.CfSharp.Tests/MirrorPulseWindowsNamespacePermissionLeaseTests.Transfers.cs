using System.IO.MemoryMappedFiles;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using CfSharp;
using MirrorPulse.CloudFiles.CfSharp;
using MirrorPulse.Core.Caching;
using MirrorPulse.Core.CloudFiles;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp.Tests;

public sealed partial class MirrorPulseWindowsNamespacePermissionLeaseTests
{
    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    public Task NativeHostTransferRetainsSourceAndBothFencesAfterOriginalCopyAndWholeTargetVerification() => RunNativeHostTransferAsync(deleteSource: false, selectedSameInstance: false);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    [DataRow(false)]
    [DataRow(true)]
    public Task NativeHostTransferAuditsBothRootsBeforeResumingOriginalFileCopy(bool loseReply) =>
        RunNativeHostTransferAsync(deleteSource: false, selectedSameInstance: false, restartBeforeVerification: loseReply);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    [DataRow(false)]
    [DataRow(true)]
    public Task NativeHostTransferDeletesOriginalRemoteSourceAfterBothRootAudits(bool loseReply) =>
        RunNativeHostTransferAsync(deleteSource: true, selectedSameInstance: false, restartBeforeVerification: loseReply);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    public Task NativeHostTransferPreservesRecreatedAcceptedSourceAndBothFencesAfterRootAudits() =>
        RunNativeHostTransferAsync(deleteSource: true, selectedSameInstance: false, restartBeforeVerification: false, recreateAcceptedSource: true);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    public Task NativeHostTransferCompletesRecreatedAcceptedSourceAfterBothRootAudits() =>
        RunNativeHostTransferAsync(deleteSource: true, retireLocal: true, completeOriginals: true, selectedSameInstance: false,
            restartBeforeVerification: false, recreateAcceptedSource: true);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    [DataRow(false)]
    [DataRow(true)]
    public Task NativeHostTransferCompletesOriginalClaimAfterBothRootAudits(bool loseReply) =>
        RunNativeHostTransferAsync(deleteSource: true, retireLocal: true, completeOriginals: true, selectedSameInstance: false,
            restartBeforeVerification: loseReply);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    [DataRow(false)]
    [DataRow(true)]
    public Task NativeHostTransferRetiresAndAcknowledgesOriginalAfterPublishedTargetRoleHandoff(bool acceptDeleteBeforeHandoff) =>
        RunNativeHostTransferAsync(deleteSource: true, retireLocal: true, completeOriginals: true, selectedSameInstance: false,
            acceptDeleteBeforePublishedHandoff: acceptDeleteBeforeHandoff);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    [DataRow(false)]
    [DataRow(true)]
    public Task NativeHostTransferPublishesOnlyUnchangedRegisteredTargetAfterRoleHandoff(bool targetEdited) =>
        RunNativeHostTransferAsync(deleteSource: true, retireLocal: true, completeOriginals: true, selectedSameInstance: false,
            targetPublicationHandoff: MirrorPulseTransferPublicationCheckpoint.AfterRegistration, editTargetBeforePublicationHandoff: targetEdited);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    public Task NativeHostTransferPublishesObservedTargetAfterRoleHandoff() =>
        RunNativeHostTransferAsync(deleteSource: true, retireLocal: true, completeOriginals: true, selectedSameInstance: false,
            targetPublicationHandoff: MirrorPulseTransferPublicationCheckpoint.AfterObservation);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    [DataRow(false)]
    [DataRow(true)]
    public Task NativeHostTransferRecoversOriginalCreationBeforeFirstObservationAcrossRoles(bool loseSdkCommitReturn) =>
        RunNativeHostTransferAsync(deleteSource: true, retireLocal: true, completeOriginals: true, selectedSameInstance: false,
            targetPublicationHandoff: MirrorPulseTransferPublicationCheckpoint.AfterCreation, loseCreationStoreCommitReturn: loseSdkCommitReturn);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    public Task NativeHostTransferRetainsUncommittedCreationWithoutAdoptingCurrentPathAcrossRoles() =>
        RunNativeHostTransferAsync(deleteSource: true, retireLocal: true, completeOriginals: true, selectedSameInstance: false,
            targetPublicationHandoff: MirrorPulseTransferPublicationCheckpoint.AfterCreation, failCreationStoreCommit: true);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    public Task NativeHostTransferRejectsIdentityMatchedReplacementOfOriginalCreationAcrossRoles() =>
        RunNativeHostTransferAsync(deleteSource: true, retireLocal: true, completeOriginals: true, selectedSameInstance: false,
            targetPublicationHandoff: MirrorPulseTransferPublicationCheckpoint.AfterCreation, replaceOriginalCreation: true);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    public Task NativeHostTransferResumesFirstSdkCreationAfterTheProductStartUnderTheSameRole() =>
        RunNativeHostTransferAsync(deleteSource: true, retireLocal: true, completeOriginals: true, selectedSameInstance: false,
            targetPublicationHandoff: MirrorPulseTransferPublicationCheckpoint.AfterStart, retryBeforeSdkCreationUnderSameRole: true);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    [DataRow(false)]
    [DataRow(true)]
    public Task NativeHostTransferReactivatesSelectedTargetBeforeFirstSdkPreparationAcrossRoles(bool startWasRecorded) =>
        RunNativeHostTransferAsync(deleteSource: true, retireLocal: true, completeOriginals: true, selectedSameInstance: false,
            targetPublicationHandoff: startWasRecorded ? MirrorPulseTransferPublicationCheckpoint.AfterStart : null,
            handoffBeforeTargetBirthStart: !startWasRecorded);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    [DataRow("absent")]
    [DataRow("absent-remote-parent")]
    [DataRow("occupied-before-copy")]
    [DataRow("occupied-after-copy")]
    [DataRow("occupied-after-retirement-start")]
    public Task NativeHostTransferRetiresLocalOnlySourceAfterVerifyingItsRemoteAbsence(string backendScenario) =>
        RunNativeHostTransferAsync(deleteSource: false, retireLocal: true, completeOriginals: true, selectedSameInstance: false,
            retirementFault: backendScenario == "occupied-after-retirement-start" ? "before-native" : null, localOnlyBackendScenario: backendScenario);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    [DataRow(false)]
    [DataRow(true)]
    public Task NativeHostTransferAcknowledgesOriginalAfterSettledSourceRoleHandoff(bool loseAcknowledgementReturn) =>
        RunNativeHostTransferAsync(deleteSource: true, retireLocal: true, completeOriginals: true, selectedSameInstance: false,
            acceptDeleteBeforePublishedHandoff: false, retireBeforePublishedHandoff: true, loseAcknowledgementReturn: loseAcknowledgementReturn);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    [DataRow("before-native")]
    [DataRow("after-native")]
    [DataRow("after-receipt")]
    public Task NativeHostTransferResumesInterruptedSourceRetirementAcrossRoles(string interruption) =>
        RunNativeHostTransferAsync(deleteSource: true, retireLocal: true, retirementFault: interruption,
            completeOriginals: true, selectedSameInstance: false, acceptDeleteBeforePublishedHandoff: false,
            retireBeforePublishedHandoff: true);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    public Task NativeHostTransferDeletesOnlyOriginalRemoteSourceWhileRetainingGuardedLocalBytes() => RunNativeHostTransferAsync(deleteSource: true, selectedSameInstance: false);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    public Task NativeHostTransferRetiresOriginalSourceThroughTheSdkAndKeepsPrivateBytesAndBothFences() =>
        RunNativeHostTransferAsync(deleteSource: true, retireLocal: true, selectedSameInstance: false);

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    public async Task NativeHostTransferSourceRetirementResumesOriginalNativeAndReceiptBoundariesAcrossStoreOwners()
    {
        foreach (string fault in new[] { "before-native", "after-native", "after-receipt", "native-receipt-write", "name-settlement-write" })
            await RunNativeHostTransferAsync(deleteSource: true, retireLocal: true, retirementFault: fault, selectedSameInstance: false);
    }

    [TestMethod]
    [DoNotParallelize]
    [TestCategory("NativeCloudFiles")]
    public Task NativeHostTransferAcknowledgesOriginalClaimAndRecoversSdkReturnBeforeReceiptAcrossStoreOwners() =>
        RunNativeHostTransferAsync(deleteSource: true, retireLocal: true, completeOriginals: true, selectedSameInstance: false);

    private static void AssertTransferAccess(string path, bool preserveOriginalAccess)
    {
        if (preserveOriginalAccess)
        {
            AssertOrdinaryDeleteAccess(path);
            return;
        }

        // This fixture explicitly seeds the old restricted tree. Check the refusal
        // without risking a disposition on the source or target needed for replay.
        using var handle = OpenRemoteMoveObservationHandle(path, 0x10000, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        int error = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
        Assert.IsTrue(handle.IsInvalid);
        Assert.AreEqual(5, error, "The legacy fixture must refuse DELETE with ERROR_ACCESS_DENIED.");
    }

    private async Task RunNativeHostTransferAsync(bool deleteSource, bool retireLocal = false, string? retirementFault = null,
        bool completeOriginals = false, bool? selectedSameInstance = null, bool? restartBeforeVerification = null,
        bool recreateAcceptedSource = false, bool? acceptDeleteBeforePublishedHandoff = null, bool retireBeforePublishedHandoff = false,
        bool loseAcknowledgementReturn = false, MirrorPulseTransferPublicationCheckpoint? targetPublicationHandoff = null,
        bool editTargetBeforePublicationHandoff = false, bool handoffBeforeTargetBirthStart = false,
        string? localOnlyBackendScenario = null, bool failCreationStoreCommit = false, bool loseCreationStoreCommitReturn = false,
        bool replaceOriginalCreation = false, bool retryBeforeSdkCreationUnderSameRole = false)
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("MIRRORPULSE_NATIVE_TEST") != "1")
            Assert.Inconclusive("Requires the disposable NativeCloudFiles verification environment.");
        MirrorPulseNamespaceExecutionSessionTests.AssertExpectedArchitecture();
        for (int attempt = selectedSameInstance == true ? 1 : 0; attempt < (selectedSameInstance == false ? 1 : 2); attempt++)
        {
            bool sameInstance = attempt == 1;
            const string nestedSourceDirectory = "local-only-folder";
            bool nestedSource = localOnlyBackendScenario == "absent-remote-parent";
            string sourceWorkerPath = nestedSource ? nestedSourceDirectory + "/original.bin" : "original.bin";
            string sourceRelativePath = "Docs/" + sourceWorkerPath;
            string directory = Path.Combine(Path.GetTempPath(), "MirrorPulse-native-tests", Guid.NewGuid().ToString("N"));
            var paths = new MirrorPulseStoragePaths(Path.Combine(directory, "sync"), Path.Combine(directory, "data"));
            var registry = new CfSharpMirrorPulseCloudRootRegistry();
            var adapter = AdapterId.Parse("example.transfer-native"); var firstInstance = InstanceId.New();
            var sourceRoot = AdapterRootRegistrationMapper.Map(adapter, firstInstance, new("docs", "Docs", "Docs", false),
                RootRegistrationState.Active, identityScope: RootIdentityScope.InstanceRoot);
            var targetRoot = AdapterRootRegistrationMapper.Map(adapter, sameInstance ? firstInstance : InstanceId.New(), new("archive", "Archive", "Archive", false),
                RootRegistrationState.Active, identityScope: RootIdentityScope.InstanceRoot);
            var router = new MirrorPulseRootRouter(paths.SyncRootPath, [sourceRoot, targetRoot]);
            using var caller = WindowsIdentity.GetCurrent();
            await using var role = new MirrorPulseNamespaceExecutionSession();
            await using var nextRole = new MirrorPulseNamespaceExecutionSession();
            await using var actor = new MirrorPulseNamespaceActor();
            await using var scheduler = new MirrorPulseInstanceScheduler();
            await using var work = new MirrorPulseNamespaceWorkAdmission([sourceRoot.RootId, targetRoot.RootId]);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var transferClock = System.Diagnostics.Stopwatch.StartNew();
            void NoteTransferStage(string stage) => TestContext.WriteLine($"HostTransferProgress: sameInstance={sameInstance}; deleteSource={deleteSource}; retireLocal={retireLocal}; completeOriginals={completeOriginals}; stage={stage}; elapsedMs={transferClock.ElapsedMilliseconds}; cancellationRequested={deadline.IsCancellationRequested}.");
            using var catalogOpenCapture = new MirrorPulseCatalogOpenCapture((phase, trace, elapsed) =>
                TestContext.WriteLine($"HostTransferCatalogOpenProgress: sameInstance={sameInstance}; deleteSource={deleteSource}; retireLocal={retireLocal}; completeOriginals={completeOriginals}; trace={trace:D}; phase={phase}; elapsedMs={elapsed}."));
            var provider = new ProtectedPermissionNoSourceProvider();
            byte[] bytes = sameInstance ? deleteSource ? new byte[4097] : [] : new byte[2_097_409]; new Random(517).NextBytes(bytes);
            try
            {
                NoteTransferStage("FixtureSetup");
                registry.Register(new(paths.SyncRootPath, "0.1.0", Guid.NewGuid(), [7, 4, 7]));
                await File.WriteAllTextAsync(Path.Combine(directory, ".mp-permission-fixture"), string.Empty, deadline.Token);
                NoteTransferStage("InitialCatalogOpen");
                await using var catalog = await MirrorPulseProductCatalog.OpenAsync(paths, deadline.Token);
                NoteTransferStage("InitialCatalogOpened");
                var state = new MirrorPulseCfSharpStateSession(paths);
                await using var fileSystem = new MirrorPulseCloudFileSystemBuilder(paths).WithStateStore(state).WithContentProvider(provider).Build();
                await role.RunNamespaceOperationAsync(async () => await fileSystem.StartAsync(deadline.Token));
                Directory.CreateDirectory(fileSystem.GetDirectory("Docs").FullPath); Directory.CreateDirectory(fileSystem.GetDirectory("Archive").FullPath);
                var fixtureItems = new List<CloudItem> { fileSystem.Root, fileSystem.GetDirectory("Docs"), fileSystem.GetDirectory("Archive") };
                if (nestedSource)
                {
                    var nestedDirectory = fileSystem.GetDirectory("Docs/" + nestedSourceDirectory);
                    Directory.CreateDirectory(nestedDirectory.FullPath);
                    fixtureItems.Add(nestedDirectory);
                }
                var sourceFile = fileSystem.GetFile(sourceRelativePath);
                fixtureItems.Add(sourceFile);
                string sourcePath = sourceFile.FullPath;
                await File.WriteAllBytesAsync(sourcePath, bytes, deadline.Token);
                var originals = new List<MirrorPulseNamespacePermissionPreparation>();
                foreach (CloudItem item in fixtureItems)
                {
                    SetProtectedFixtureUserOwner(item, caller.User!);
                    await using var lease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(item, router, deadline.Token);
                    var observed = await lease.InspectAsync(deadline.Token);
                    var baseline = new MirrorPulseNamespacePermissionBaseline(Guid.NewGuid(), observed.RootId, observed.LocalObject,
                        observed.RelativePath, observed.IsDirectory, observed.OwnerSid, observed.Dacl, observed.ObservedAt);
                    originals.Add(new(baseline, new(Guid.NewGuid(), baseline.EvidenceId, baseline.LocalObject, baseline.RootId,
                        baseline.RelativePath, MirrorPulseNamespacePermissionChangeKind.Protect, role.RoleSid.Value, baseline.OriginalDacl,
                        MirrorPulseNamespacePermissionPolicy.CreateProtectedDacl(role, baseline.IsDirectory), DateTimeOffset.UtcNow)));
                }
                bool preserveOriginalAccess = completeOriginals || restartBeforeVerification is not null;
                if (preserveOriginalAccess)
                {
                    // Match production capture: a legacy ACL write on the anchor after
                    // capturing the descendants would invalidate their inherited descriptors.
                    var anchor = originals.Single(original => original.Baseline.RootId is null);
                    var captured = new List<MirrorPulseNamespacePermissionPreparation>
                    {
                        anchor with
                        {
                            Intent = anchor.Intent with
                            {
                                TargetDacl = anchor.Baseline.OriginalDacl,
                                PreserveOriginalAccess = true,
                            },
                        },
                    };
                    await using var capturePermissions = new MirrorPulseNamespacePermissionCoordinator(catalog);
                    var capture = new MirrorPulseNamespaceInitialTreeCapture(fileSystem, catalog, router, role, actor, scheduler, capturePermissions);
                    foreach (var root in new[] { sourceRoot, targetRoot })
                    {
                        var tree = await capture.CaptureAsync(root.RootId, Guid.NewGuid(), deadline.Token);
                        Assert.AreEqual(MirrorPulseNamespacePermissionTreePhase.Sealed, tree.Phase);
                        int after = -1;
                        while (true)
                        {
                            var page = await catalog.ReadNamespacePermissionTreeMembersAsync(tree.Definition.ManifestId, after, 256, deadline.Token);
                            if (page.Count == 0) break;
                            captured.AddRange(page.Select(entry => entry.Preparation)); after = page[^1].Sequence;
                        }
                    }
                    Assert.HasCount(fixtureItems.Count, captured); originals = captured;
                }
                await catalog.PrepareNamespacePermissionChangesAsync(originals, deadline.Token);
                await using (var permissions = new MirrorPulseNamespacePermissionCoordinator(catalog))
                    await role.RunNamespaceOperationAsync(async () =>
                    {
                        foreach (var original in originals.AsEnumerable().Reverse())
                        {
                            var identity = original.Baseline.IsDirectory ? null : router.CreateFileIdentity(sourceRoot.InstanceId, "docs", "local:original");
                            var applied = await permissions.ApplyProtectedAsync(original.Intent.OperationId,
                                NativeOriginalMemberItem(fileSystem, original.Baseline), router, identity, deadline.Token);
                            Assert.AreEqual(MirrorPulseNamespacePermissionOutcome.Verified, applied.Permission!.Outcome);
                        }
                    });
                var manifest = new AdapterManifest(1, adapter, "Example", "1.0.0", new(1, 2),
                    new Dictionary<string, string> { ["win-x64"] = "worker/adapter.exe", ["win-arm64"] = "worker/adapter.exe" },
                    new(null), new(null, null), new(true, false, true, true), ["en-US"], "1.0.0",
                    [new("docs", "Docs", "Docs", false), new("archive", "Archive", "Archive", false)]);
                var installed = new InstalledAdapter(manifest, InstallId.New(), Path.GetTempPath(), new(new string('A', 64)),
                    AdapterInstallSource.LocalFile, null, true, DateTimeOffset.UtcNow, AdapterLifecycleState.Installed);
                AdapterInstance Instance(InstanceId id) => new(adapter, installed.InstallId, id, "Storage", new Dictionary<string, string>(), [],
                    Path.GetTempPath(), Path.GetTempPath(), true, AdapterLifecycleState.Configured, null, DateTimeOffset.UtcNow);
                await catalog.SaveAdapterTopologyAsync(new([installed], sameInstance ? [Instance(firstInstance)] :
                    [Instance(firstInstance), Instance(targetRoot.InstanceId)], [sourceRoot, targetRoot]), deadline.Token);
                var members = new Dictionary<Guid, MirrorPulseNamespaceMemberRegistration>();
                await RegisterNativeOriginalMembersAsync(fileSystem, catalog, router, role, originals, members, actor, deadline.Token);
                if (completeOriginals || restartBeforeVerification is not null)
                {
                    foreach (var entry in originals)
                    {
                        Assert.IsTrue(entry.Intent.PreserveOriginalAccess);
                        await using var retained = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(
                            NativeOriginalMemberItem(fileSystem, entry.Baseline), router, deadline.Token);
                        var actual = await retained.InspectAsync(deadline.Token);
                        Assert.AreEqual(entry.Baseline.LocalObject, actual.LocalObject);
                        Assert.AreEqual(entry.Baseline.OriginalDacl, actual.Dacl);
                    }
                }
                var member = members.Values.Single(item => !item.IsDirectory);
                var target = members.Values.Single(item => item.RelativePath == "Archive");
                if (deleteSource)
                    await PrepareTransferAcceptedSourceAsync(sourceFile, catalog, router, role, actor,
                        sourceRoot, bytes, deadline.Token, message => TestContext.WriteLine(message));
                string acceptedSourceSha256 = Convert.ToHexString(SHA256.HashData(bytes));
                if (recreateAcceptedSource)
                {
                    bytes[0] ^= 0x5A;
                    bytes[^1] ^= 0xA5;
                }
                var nativeBefore = await sourceFile.InspectAsync(deadline.Token);
                long? originalOfficialFileId = null;
                CloudItemState? originalOfficialSource = null;
                if (retireLocal)
                {
                    await using var read = await state.OpenStore.BeginTransactionAsync(deadline.Token);
                    var originalItem = await read.Items.GetByItemIdAsync(nativeBefore.ItemId!.Value, deadline.Token);
                    Assert.IsNotNull(originalItem); originalOfficialFileId = originalItem.LocalFileId;
                    originalOfficialSource = originalItem;
                    await read.RollbackAsync(deadline.Token);
                }
                await fileSystem.DisposeAsync();
                var worker = new TransferNativeWorker(role, caller.User!, targetRoot, bytes, sourceWorkerPath)
                { LocalOnlySourceListedRemotely = localOnlyBackendScenario == "occupied-before-copy" };
                var transport = new MirrorPulseNormalUserWorkerTransport(role, worker, worker, worker, worker, worker);
                int targetProtocol = 1;
                MirrorPulseTransferWorkerServices Services(MirrorPulseNormalUserWorkerTransport source) =>
                    new(source, source, source, source, id => id == targetRoot.InstanceId ? targetProtocol : 2, source);
                MirrorPulseTransferPublicationCheckpoint? publicationCut = null; int publicationFaults = 0;
                MirrorPulseLocalFileBinding? originalCreationBinding = null;
                var projectionFault = new MirrorPulseTransferProjectionCommitFault(role.RoleSid);
                var acknowledgementFault = new TransferNativeAcknowledgementFault(paths);
                ValueTask AcknowledgementCheckpoint(MirrorPulseTransferAcknowledgementCheckpoint checkpoint, CancellationToken token)
                {
                    if (!loseAcknowledgementReturn) return acknowledgementFault.CheckpointAsync(checkpoint, token);
                    return checkpoint == MirrorPulseTransferAcknowledgementCheckpoint.AfterSdkAcknowledgement
                        ? ValueTask.FromException(new IOException("Synthetic interruption after the original SDK ACK returned."))
                        : ValueTask.CompletedTask;
                }
                int retirementFaults = 0, nativeDeleteCalls = 0; bool sqlFaultArmed = false;
                async ValueTask RetirementCheckpoint(MirrorPulseTransferSourceRetirementCheckpoint checkpoint, CancellationToken stop)
                {
                    if (checkpoint == MirrorPulseTransferSourceRetirementCheckpoint.BeforeNativeDeletion)
                    {
                        Assert.AreEqual(localOnlyBackendScenario is null ? 1 : 0, worker.Deletes);
                        Assert.AreEqual(localOnlyBackendScenario is null, worker.SourceDeleted);
                        Assert.ThrowsExactly<IOException>(() =>
                        { using var late = new FileStream(sourcePath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete); });
                        if (!sqlFaultArmed && retirementFault is "native-receipt-write" or "name-settlement-write")
                        {
                            sqlFaultArmed = true;
                            int phase = retirementFault == "native-receipt-write" ? 1 : 2;
                            await ExecuteTransferPublicationFixtureSqlAsync(paths,
                                $"CREATE TRIGGER fail_transfer_retirement_boundary BEFORE UPDATE ON namespace_member_retirements WHEN NEW.phase={phase} BEGIN SELECT RAISE(ABORT,'owned-transfer-retirement-gap'); END;", stop);
                        }
                    }
                    bool selected = retirementFault switch
                    {
                        "before-native" => checkpoint == MirrorPulseTransferSourceRetirementCheckpoint.BeforeNativeDeletion,
                        "after-native" => checkpoint == MirrorPulseTransferSourceRetirementCheckpoint.AfterNativeDeletion,
                        "after-receipt" => checkpoint == MirrorPulseTransferSourceRetirementCheckpoint.AfterNativeReceipt,
                        _ => false,
                    };
                    if (selected && retirementFaults == 0)
                    {
                        retirementFaults++;
                        throw new InvalidOperationException("Synthetic interruption at the original transfer source retirement boundary.");
                    }
                    if (checkpoint == MirrorPulseTransferSourceRetirementCheckpoint.BeforeNativeDeletion) nativeDeleteCalls++;
                }
                CloudLocalChangeFeed? originalJournal = null, currentJournal = null;
                MirrorPulseJournalUploadSource? currentJournalSource = null;
                CloudFileSystem? currentJournalFileSystem = null;
                MirrorPulseCfSharpStateSession? currentState = null;
                void ObserveJournal(CloudLocalChangeFeed feed)
                { Assert.IsTrue(feed.IsStarted); originalJournal ??= feed; currentJournal = feed; }
                void ObserveJournalOwner(CloudFileSystem journalFileSystem, MirrorPulseCfSharpStateSession journalState)
                {
                    currentJournalFileSystem = journalFileSystem;
                    currentState = journalState;
                }
                Task ReconcileCurrentJournalAsync(CancellationToken stop) =>
                    ReconcileTransferFixtureJournalAsync(currentJournalFileSystem!, currentJournal!, currentState!, router,
                        catalog, transport, transport, stop);
                var factory = new CfSharpMirrorPulseCloudRuntimeFactory(provider: new MirrorPulseDemandProvider(router, transport, namespaceWork: work),
                    router: router, catalog: catalog, mayDispatch: _ => true,
                    scheduler: scheduler, namespaceExecution: role, namespaceActor: actor, namespaceWork: work, transfers: Services(transport))
                {
                    StateStoreDecorator = projectionFault.Wrap,
                    TransferJournalReady = ObserveJournal,
                    TransferJournalOwnerReady = ObserveJournalOwner,
                    TransferJournalSourceReady = source => currentJournalSource = source,
                    TransferSourceRetirementCheckpoint = retireLocal ? RetirementCheckpoint : null,
                    TransferAcknowledgementCheckpoint = completeOriginals && localOnlyBackendScenario is null ? AcknowledgementCheckpoint : null,
                    TransferPublicationCheckpoint = (checkpoint, _) =>
                    {
                        if (checkpoint != publicationCut) return ValueTask.CompletedTask;
                        publicationCut = null; publicationFaults++;
                        return ValueTask.FromException(new IOException("Synthetic transfer publication cut after durable native facts."));
                    }
                };
                IMirrorPulseCloudRuntime CreateAcknowledgementRecoveryOwner(MirrorPulseNamespaceWorkAdmission admission) =>
                    new CfSharpMirrorPulseCloudRuntimeFactory(
                        provider: new MirrorPulseDemandProvider(router, transport, namespaceWork: admission),
                        router: router, catalog: catalog, mayDispatch: _ => true, scheduler: scheduler,
                        namespaceExecution: role, namespaceActor: actor, namespaceWork: admission, transfers: Services(transport))
                    {
                        StateStoreDecorator = projectionFault.Wrap,
                        TransferJournalReady = ObserveJournal,
                        TransferJournalOwnerReady = ObserveJournalOwner,
                        TransferJournalSourceReady = source => currentJournalSource = source,
                        TransferSourceRetirementCheckpoint = RetirementCheckpoint,
                        TransferAcknowledgementCheckpoint = acknowledgementFault.CheckpointAsync
                    }.Create(paths);
                NoteTransferStage("ProtectedMembershipReady");
                Guid operation = Guid.NewGuid(); MirrorPulseNamespaceTransferCopy verified; MirrorPulseNamespaceRetirement? retired = null;
                await using (var runtime = factory.Create(paths))
                {
                    await runtime.StartAsync(deadline.Token);
                    NoteTransferStage("RuntimeStarted");
                    CloudLocalChangeFeed journal = originalJournal ?? throw new AssertFailedException("The transfer-only Host did not start its original public journal.");
                    await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
                        await runtime.PrepareNamespaceTransferAsync(operation, member.MemberId, target.MemberId, "moved.bin", deadline.Token));
                    await using (var ready = await work.BeginRecoveryAsync([sourceRoot.RootId, targetRoot.RootId], deadline.Token)) ready.CompleteAfterFreshAudit();
                    await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
                        await runtime.PrepareNamespaceTransferAsync(operation, member.MemberId, target.MemberId, "moved.bin", deadline.Token));
                    Assert.IsNull(await catalog.ReadNamespaceTransferAsync(operation, deadline.Token));
                    Assert.IsEmpty(await catalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token)); targetProtocol = 2;
                    if (deleteSource && restartBeforeVerification is not null && !recreateAcceptedSource)
                    {
                        // Exercise accepted-placeholder recovery without FileMode.Create
                        // replacing its reparse state with an ordinary dirty file.
                        using var edit = new FileStream(sourcePath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                        edit.WriteByte((byte)(bytes[0] ^ 0xFF));
                        await edit.FlushAsync(deadline.Token);
                        edit.Position = 0;
                        await edit.WriteAsync(bytes, deadline.Token);
                        await edit.FlushAsync(deadline.Token);
                    }
                    else if (completeOriginals && restartBeforeVerification is null && retirementFault is null && !retireBeforePublishedHandoff)
                    {
                        // Keep the accepted placeholder through the original ACK cut.
                        await using var edit = new FileStream(sourcePath, FileMode.Open, FileAccess.Write, FileShare.Read);
                        await edit.WriteAsync(bytes, deadline.Token);
                        edit.Flush(flushToDisk: true);
                    }
                    else
                    {
                        await File.WriteAllBytesAsync(sourcePath, [31], deadline.Token);
                        await File.WriteAllBytesAsync(sourcePath, bytes, deadline.Token);
                    }
                    var originalContentIds = await WaitForTransferOriginalContentJournalAsync(journal, nativeBefore.ItemId!.Value,
                        deadline.Token, ReconcileCurrentJournalAsync);
                    NoteTransferStage("OriginalJournalObserved");
                    string inputDirectory = Path.Combine(paths.DataRootPath, "state", "transfer-inputs");
                    MirrorPulseNamespaceTransferCopy prepared;
                    try
                    {
                        prepared = await PrepareTransferAfterReconciliationAsync(
                            stop => runtime.PrepareNamespaceTransferAsync(operation, member.MemberId, target.MemberId, "moved.bin", stop),
                            ReconcileCurrentJournalAsync, deadline.Token);
                    }
                    catch (InvalidOperationException error) when
                        (error.Message == "An affected original source observation requires separate proved journal ownership.")
                    {
                        var scan = await journal.BeginScanAsync(deadline.Token);
                        var page = await journal.ReadAfterMetadataValidationAsync(scan, 0, 64, deadline.Token);
                        var path = member.RelativePath.Replace(Path.DirectorySeparatorChar, '/');
                        var recorded = page.Changes.Where(change =>
                            string.Equals(change.RelativePath.Replace(Path.DirectorySeparatorChar, '/'), path, StringComparison.OrdinalIgnoreCase) ||
                            change.ItemId == nativeBefore.ItemId);
                        foreach (var observation in recorded)
                            TestContext.WriteLine($"TransferSourceObservation kind={observation.Kind}; sequence={observation.Sequence}; " +
                                $"itemPresent={observation.ItemId is not null}; originalItem={observation.ItemId == nativeBefore.ItemId}; " +
                                $"exactPath={observation.RelativePath.Replace(Path.DirectorySeparatorChar, '/') == path}; " +
                                $"directory={observation.IsDirectory}; previousPathPresent={observation.PreviousRelativePath is not null}.");
                        Assert.IsNull(await catalog.ReadNamespaceTransferAsync(operation, deadline.Token));
                        Assert.IsEmpty(await catalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                        if (Directory.Exists(inputDirectory)) Assert.IsEmpty(Directory.GetFiles(inputDirectory));
                        TestContext.WriteLine("TransferJournalRefused: noPrivateInput=True; noAdmission=True; noFences=True.");
                        throw;
                    }
                    NoteTransferStage("CommandPrepared");
                    CollectionAssert.AreEqual(new[] { prepared.Plan.PrivateContentId.ToString("N") + ".bin" },
                        Directory.GetFiles(inputDirectory).Select(Path.GetFileName).ToArray());
                    Assert.AreEqual(2, prepared.Plan.Version); Assert.IsNotNull(prepared.Plan.CommandOrigin);
                    Assert.AreEqual(operation, prepared.Plan.CommandOrigin.CommandId);
                    Assert.AreEqual(member.MemberId, prepared.Plan.CommandOrigin.SourceMemberId);
                    Assert.AreEqual(target.MemberId, prepared.Plan.CommandOrigin.TargetParentMemberId);
                    Assert.AreEqual("moved.bin", prepared.Plan.CommandOrigin.TargetName);
                    Assert.IsTrue(prepared.Plan.CommandOrigin.RequestedAt <= prepared.Plan.PreparedAt);
                    Assert.IsNotNull(prepared.JournalClaim);
                    Assert.AreEqual(operation, prepared.JournalClaim.OperationId);
                    Assert.IsTrue(prepared.Plan.PreparedAt <= prepared.JournalClaim.CapturedAt);
                    Assert.IsNull(prepared.Acknowledgement);
                    foreach (Guid originalId in originalContentIds)
                    {
                        Assert.IsTrue(prepared.JournalClaim.Members.Any(change => change.OperationId == originalId));
                        Assert.AreEqual(operation, await catalog.ReadNamespaceTransferJournalOwnerAsync(originalId, deadline.Token));
                    }
                    var fenced = await new MirrorPulseJournalUploadSource(journal, router, catalog, _ => true).ReadPendingAsync(deadline.Token);
                    Assert.IsEmpty(fenced.ReadyCommands); Assert.IsFalse(fenced.RequiresFullRescan);
                    Assert.IsGreaterThan(0, fenced.DeferredCount);
                    foreach (Guid originalId in originalContentIds)
                        Assert.IsNull(await catalog.ReadWorkerRequestAsync(originalId, deadline.Token),
                            "Atomic original ownership and both root fences must prevent a competing ordinary request before copy.");
                    var stillPending = await ReadTransferOriginalJournalIdsAsync(journal, deadline.Token);
                    foreach (Guid originalId in originalContentIds) Assert.IsTrue(stillPending.Contains(originalId));
                    worker.Plan = prepared.Plan;
                    Assert.AreEqual(nativeBefore.LocalBinding!.LocalFileId, prepared.Plan.Source.Context.Member.LocalObject.LocalFileId);
                    Assert.IsNull(prepared.CopyStartedAt); Assert.AreEqual(bytes.LongLength, prepared.Plan.Length);
                    if (recreateAcceptedSource)
                    {
                        Assert.AreNotEqual(acceptedSourceSha256, prepared.Plan.Sha256);
                        Assert.IsFalse(File.GetAttributes(sourcePath).HasFlag(FileAttributes.ReparsePoint));
                    }
                    await Assert.ThrowsExactlyAsync<MirrorPulseMutationAmbiguousException>(async () =>
                        await runtime.PrepareNamespaceTransferTargetBirthAsync(operation, deadline.Token));
                    AssertTransferAccess(sourcePath, preserveOriginalAccess);
                    NoteTransferStage("CopyFaultChecksBegin");
                    if (sameInstance)
                    {
                        await File.WriteAllBytesAsync(sourcePath, [9], deadline.Token);
                        await Assert.ThrowsExactlyAsync<IOException>(async () => await runtime.CopyNamespaceTransferAsync(operation, deadline.Token));
                        Assert.AreEqual(0, worker.Uploads); Assert.IsNull((await catalog.ReadNamespaceTransferAsync(operation, deadline.Token))!.CopyStartedAt);
                        Assert.AreEqual(prepared.JournalClaim, (await catalog.ReadNamespaceTransferAsync(operation, deadline.Token))!.JournalClaim);
                        await File.WriteAllBytesAsync(sourcePath, bytes, deadline.Token);
                    }
                    using (var mappingInput = new FileStream(sourcePath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
                    using (var mapping = MemoryMappedFile.CreateFromFile(mappingInput, null, Math.Max(1, bytes.Length), MemoryMappedFileAccess.ReadWrite,
                        HandleInheritability.None, leaveOpen: true))
                    using (var view = mapping.CreateViewAccessor())
                    {
                        mappingInput.Dispose();
                        await Assert.ThrowsExactlyAsync<IOException>(async () => await runtime.CopyNamespaceTransferAsync(operation, deadline.Token));
                        Assert.AreEqual(0, worker.Uploads);
                        var unchanged = (await catalog.ReadNamespaceTransferAsync(operation, deadline.Token))!;
                        Assert.IsNull(unchanged.CopyStartedAt); Assert.AreEqual(prepared.JournalClaim, unchanged.JournalClaim);
                    }
                    // Mapping an empty file requires a nonzero capacity and extends
                    // the fixture. Undo only that deliberate change after the view closes.
                    if (bytes.Length == 0)
                    {
                        Assert.AreEqual(1L, new FileInfo(sourcePath).Length);
                        await File.WriteAllBytesAsync(sourcePath, bytes, deadline.Token);
                        Assert.AreEqual(prepared.Plan.Length, new FileInfo(sourcePath).Length);
                    }
                    if (localOnlyBackendScenario == "occupied-before-copy")
                    {
                        Assert.IsNull(prepared.Plan.SourceRemoteRevision);
                        await Assert.ThrowsExactlyAsync<IOException>(async () =>
                            await runtime.CopyNamespaceTransferAsync(operation, deadline.Token));
                        Assert.AreEqual(0, worker.Uploads);
                        Assert.AreEqual(0, worker.Deletes);
                        Assert.AreEqual(prepared, await runtime.ReadNamespaceTransferAsync(operation, deadline.Token));
                        Assert.HasCount(2, await catalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                        CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(sourcePath, deadline.Token));
                        return;
                    }
                    if (restartBeforeVerification is { } loseReply)
                    {
                        if (loseReply)
                        {
                            worker.SupportsPreparedCopies = true;
                            worker.LoseCopyReply = true;
                            await Assert.ThrowsExactlyAsync<IOException>(async () => await runtime.CopyNamespaceTransferAsync(operation, deadline.Token));
                        }
                        var originalCopy = await runtime.ReadNamespaceTransferAsync(operation, deadline.Token);
                        Assert.IsNull(originalCopy.CopyAcceptedAt);
                        Assert.AreEqual(loseReply, originalCopy.CopyUsesWorkerPreparation);
                        Assert.AreEqual(loseReply, originalCopy.CopyStartedAt is not null);
                        await runtime.DisposeAsync();
                        await catalog.DisposeAsync();

                        await using var reopenedCatalog = await MirrorPulseProductCatalog.OpenAsync(paths, deadline.Token);
                        await using var reopenedWork = new MirrorPulseNamespaceWorkAdmission([sourceRoot.RootId, targetRoot.RootId]);
                        worker.ExpectedNamespaceRole = nextRole.RoleSid;
                        var reopenedTransport = new MirrorPulseNormalUserWorkerTransport(nextRole, worker, worker, worker, worker, worker);
                        MirrorPulseCfSharpStateSession? recoveredState = null;
                        var reopenedFactory = new CfSharpMirrorPulseCloudRuntimeFactory(
                            provider: new MirrorPulseDemandProvider(router, reopenedTransport, namespaceWork: reopenedWork),
                            router: router, catalog: reopenedCatalog, mayDispatch: _ => true, scheduler: scheduler,
                            namespaceExecution: nextRole, namespaceActor: actor, namespaceWork: reopenedWork, transfers: Services(reopenedTransport),
                            initializeNamespaceOnStart: true)
                        { StateStoreDecorator = owner => { recoveredState = (MirrorPulseCfSharpStateSession)owner; return owner; } };
                        await using var nextRuntime = reopenedFactory.Create(paths);
                        await nextRuntime.StartAsync(deadline.Token);
                        if (completeOriginals)
                        {
                            Assert.IsNotNull(recoveredState);
                            await using var beforeAcknowledgement = await recoveredState.OpenStore.BeginTransactionAsync(deadline.Token);
                            foreach (Guid id in prepared.JournalClaim.Members.Select(change => change.OperationId))
                                Assert.IsNotNull(await beforeAcknowledgement.Operations.GetAsync(id, deadline.Token));
                            await beforeAcknowledgement.RollbackAsync(deadline.Token);
                        }
                        worker.BeforeUpload = async token =>
                        {
                            var audits = await reopenedCatalog.ReadFileTransferRecoveryAuditIdsAsync(operation, nextRole.RoleSid.Value, token);
                            CollectionAssert.AreEquivalent(new[] { sourceRoot.RootId, targetRoot.RootId }, audits.Keys.ToArray());
                        };
                        var recovered = await nextRuntime.CopyNamespaceTransferAsync(operation, deadline.Token);
                        if (recreateAcceptedSource)
                            Assert.IsTrue(File.GetAttributes(sourcePath).HasFlag(FileAttributes.ReparsePoint));
                        Assert.AreEqual(prepared.Plan, recovered.Plan);
                        Assert.AreEqual(prepared.JournalClaim, recovered.JournalClaim);
                        Assert.AreEqual("target-v1", recovered.AcceptedRevision);
                        if (loseReply) Assert.AreEqual(originalCopy.CopyStartedAt, recovered.CopyStartedAt);
                        verified = await nextRuntime.VerifyNamespaceTransferTargetAsync(operation, deadline.Token);
                        Assert.AreEqual(prepared.Plan.Sha256, verified.TargetVerification?.Sha256);
                        Assert.AreEqual(loseReply ? 2 : 1, worker.Uploads);
                        Assert.AreEqual(loseReply ? 1 : 0, worker.PreparedCopyPublications);
                        Assert.AreEqual(0, worker.Deletes);
                        Assert.IsNull(verified.SourceDeletion);
                        Assert.IsFalse(File.Exists(Path.Combine(paths.SyncRootPath, "Archive", "moved.bin")));
                        var birthed = await nextRuntime.PrepareNamespaceTransferTargetBirthAsync(operation, deadline.Token);
                        Assert.IsNotNull(birthed.TargetBirth);
                        Assert.AreEqual(2, birthed.TargetBirth.Version);
                        Assert.AreEqual(nextRole.RoleSid.Value, birthed.TargetBirth.Birth.RoleSid);
                        Assert.IsNotNull(birthed.TargetBirth.RecoveredParent);
                        Assert.AreEqual(target.MemberId, birthed.TargetBirth.RecoveredParent.Context.Member.MemberId);
                        worker.HydrationIdentity = new(birthed.TargetBirth.Plan.ItemId, birthed.TargetBirth.Plan.RemoteId, birthed.TargetBirth.Plan.RemoteRevision);
                        var published = await nextRuntime.PublishNamespaceTransferTargetAsync(operation, deadline.Token);
                        Assert.IsNotNull(published.TargetPublication);
                        Assert.AreEqual(birthed.TargetBirth, published.TargetBirth);
                        var publishedMember = await nextRuntime.InspectNamespaceMemberAsync("Archive/moved.bin", false, deadline.Token);
                        Assert.AreEqual(birthed.TargetBirth.Plan.ItemId, publishedMember.NativeItemId);
                        Assert.AreEqual(published.TargetPublication.MemberId, publishedMember.MemberId);
                        Assert.AreEqual(published, await nextRuntime.PublishNamespaceTransferTargetAsync(operation, deadline.Token));
                        if (recreateAcceptedSource && !retireLocal)
                        {
                            Assert.AreEqual(0, worker.Deletes); Assert.IsFalse(worker.SourceDeleted);
                            Assert.IsNull(published.SourceDeletion);
                            Assert.IsNull(published.Acknowledgement);
                            CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(sourcePath, deadline.Token));
                            Assert.HasCount(2, await reopenedCatalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                            Assert.IsFalse(reopenedWork.IsAdmitted(sourceRoot.RootId));
                            Assert.IsFalse(reopenedWork.IsAdmitted(targetRoot.RootId));
                            return;
                        }
                        if (deleteSource)
                        {
                            var sourceAtRetirement = originalOfficialSource;
                            if (retireLocal && recreateAcceptedSource)
                            {
                                Assert.IsNotNull(recoveredState);
                                await using var beforeRetirement = await recoveredState.OpenStore.BeginTransactionAsync(deadline.Token);
                                sourceAtRetirement = await beforeRetirement.Items.GetByItemIdAsync(originalOfficialSource!.ItemId, deadline.Token);
                                Assert.IsNotNull(sourceAtRetirement);
                                Assert.AreEqual(originalOfficialSource.RemoteId, sourceAtRetirement.RemoteId);
                                Assert.AreEqual(originalOfficialSource.RelativePath, sourceAtRetirement.RelativePath);
                                Assert.AreEqual(originalOfficialSource.RemoteRevision, sourceAtRetirement.RemoteRevision);
                                Assert.IsNotNull(sourceAtRetirement.LocalFileId);
                                if (originalOfficialSource.LocalFileId is { } originalTrackingId)
                                    Assert.AreEqual(originalTrackingId, sourceAtRetirement.LocalFileId.Value);
                                Assert.IsFalse(sourceAtRetirement.IsTombstone);
                                await beforeRetirement.RollbackAsync(deadline.Token);
                            }
                            var deleted = await nextRuntime.DeleteNamespaceTransferSourceAsync(operation, deadline.Token);
                            Assert.AreEqual(prepared.Plan, deleted.Plan);
                            Assert.AreEqual(prepared.JournalClaim, deleted.JournalClaim);
                            Assert.IsNotNull(deleted.SourceDeletion?.AcceptedAt);
                            Assert.AreEqual(prepared.Plan.DeleteOperationId, deleted.SourceDeletion.DeleteOperationId);
                            Assert.AreEqual(published.TargetBirth, deleted.TargetBirth);
                            Assert.AreEqual(deleted, await nextRuntime.DeleteNamespaceTransferSourceAsync(operation, deadline.Token));
                            Assert.AreEqual(1, worker.Deletes);
                            Assert.IsTrue(worker.SourceDeleted);
                            Assert.IsNull(deleted.Acknowledgement);
                            if (retireLocal)
                            {
                                var retiredSource = await nextRuntime.RetireNamespaceTransferSourceAsync(operation, deadline.Token);
                                Assert.AreEqual(MirrorPulseNamespaceRetirementPhase.Completed, retiredSource.Phase);
                                Assert.AreEqual(4, retiredSource.Intent.TransferEntry!.Version);
                                Assert.AreEqual(nextRole.RoleSid.Value, retiredSource.Intent.RoleSid);
                                Assert.IsNotNull(retiredSource.Intent.TransferEntry.RecoveredSourceParent);
                                Assert.AreEqual(nextRole.RoleSid.Value, retiredSource.Intent.TransferEntry.RecoveredSourceParent.Context.Protection.RoleSid);
                                AssertOriginalTransferSourceProjection(retiredSource, sourceAtRetirement!, member.LocalObject);
                                Assert.IsFalse(File.Exists(sourcePath));
                                Assert.HasCount(2, await reopenedCatalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                                Assert.AreEqual(retiredSource, await nextRuntime.RetireNamespaceTransferSourceAsync(operation, deadline.Token));
                                var completed = await nextRuntime.CompleteNamespaceTransferAsync(operation, deadline.Token);
                                Assert.IsNotNull(completed.Acknowledgement?.AcknowledgedAt);
                                Assert.AreEqual(prepared.Plan, completed.Plan);
                                Assert.AreEqual(prepared.JournalClaim, completed.JournalClaim);
                                Assert.AreEqual(1, worker.Deletes);
                                Assert.IsEmpty(await reopenedCatalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                                Assert.IsTrue(reopenedWork.IsAdmitted(sourceRoot.RootId));
                                Assert.IsTrue(reopenedWork.IsAdmitted(targetRoot.RootId));
                                Assert.IsNotNull(recoveredState);
                                await using (var afterAcknowledgement = await recoveredState.OpenStore.BeginTransactionAsync(deadline.Token))
                                {
                                    foreach (Guid id in prepared.JournalClaim.Members.Select(change => change.OperationId))
                                        Assert.IsNull(await afterAcknowledgement.Operations.GetAsync(id, deadline.Token));
                                    await afterAcknowledgement.RollbackAsync(deadline.Token);
                                }
                                Assert.AreEqual(completed, await nextRuntime.CompleteNamespaceTransferAsync(operation, deadline.Token));
                                CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(Path.Combine(paths.SyncRootPath, "Archive", "moved.bin"), deadline.Token));
                                return;
                            }
                            Assert.IsNull(await reopenedCatalog.ReadNamespaceRetirementAsync(prepared.Plan.DeleteOperationId, deadline.Token));
                        }
                        CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(sourcePath, deadline.Token));
                        Assert.HasCount(2, await reopenedCatalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                        Assert.IsFalse(reopenedWork.IsAdmitted(sourceRoot.RootId));
                        Assert.IsFalse(reopenedWork.IsAdmitted(targetRoot.RootId));
                        return;
                    }
                    var accepted = await runtime.CopyNamespaceTransferAsync(operation, deadline.Token);
                    NoteTransferStage("CopyReturned");
                    Assert.AreEqual("target-v1", accepted.AcceptedRevision);
                    Assert.IsNotNull(accepted.JournalClaim);
                    Assert.AreEqual(prepared.JournalClaim, accepted.JournalClaim,
                        "Copy must retain the original admission claim without recapturing later notifications.");
                    Assert.IsGreaterThanOrEqualTo(originalContentIds.Count, accepted.JournalClaim.Members.Count);
                    foreach (Guid originalId in originalContentIds)
                    {
                        Assert.IsTrue(accepted.JournalClaim.Members.Any(change => change.OperationId == originalId));
                        Assert.AreEqual(operation, await catalog.ReadNamespaceTransferJournalOwnerAsync(originalId, deadline.Token));
                    }
                    Assert.IsTrue(accepted.JournalClaim.CapturedAt <= accepted.CopyStartedAt);
                    verified = await runtime.VerifyNamespaceTransferTargetAsync(operation, deadline.Token);
                    NoteTransferStage("TargetVerified");
                    Assert.IsNotNull(verified.TargetVerification); Assert.AreEqual("target:original", verified.TargetVerification.RemoteId);
                    verified = await runtime.PrepareNamespaceTransferTargetBirthAsync(operation, deadline.Token);
                    Assert.IsNotNull(verified.TargetBirth);
                    var targetIdentity = router.CreateFileIdentity(targetRoot.InstanceId, targetRoot.UniquenessKey, "target:original", "target-v1");
                    worker.HydrationIdentity = targetIdentity;
                    Assert.AreEqual(targetIdentity.ItemId, verified.TargetBirth.Plan.ItemId);
                    Assert.AreEqual(targetIdentity.RemoteId, verified.TargetBirth.Plan.RemoteId);
                    Assert.AreNotEqual(prepared.Plan.Source.Identity.ItemId, verified.TargetBirth.Plan.ItemId);
                    Assert.AreEqual(MirrorPulseNamespaceBirthOrigin.TransferTarget, verified.TargetBirth.Birth.Origin);
                    Assert.IsNull(await catalog.ReadNamespaceBirthStartAsync(verified.TargetBirth.Birth.OperationId, deadline.Token));
                    Assert.AreEqual(verified, await runtime.PrepareNamespaceTransferTargetBirthAsync(operation, deadline.Token));
                    if (targetPublicationHandoff is not null || handoffBeforeTargetBirthStart)
                    {
                        Guid birthId = verified.TargetBirth.Birth.OperationId;
                        if (targetPublicationHandoff is { } publicationCheckpoint)
                        {
                            if (failCreationStoreCommit || loseCreationStoreCommitReturn)
                                projectionFault.Arm(verified.TargetBirth.Plan.ItemId,
                                    Path.Combine(paths.SyncRootPath, "Archive", "moved.bin"), loseCreationStoreCommitReturn);
                            else publicationCut = publicationCheckpoint;
                            await Assert.ThrowsExactlyAsync<IOException>(async () => await runtime.PublishNamespaceTransferTargetAsync(operation, deadline.Token));
                            Assert.AreEqual(1, failCreationStoreCommit || loseCreationStoreCommitReturn ? projectionFault.Failures : publicationFaults);
                            Assert.AreEqual(loseCreationStoreCommitReturn, projectionFault.CommittedBeforeFailure);
                        }
                        else
                        {
                            Assert.IsNull(await catalog.ReadNamespaceBirthStartAsync(birthId, deadline.Token));
                            Assert.IsFalse(File.Exists(Path.Combine(paths.SyncRootPath, "Archive", "moved.bin")));
                        }
                        var observation = await catalog.ReadNamespaceBirthObservationAsync(birthId, deadline.Token);
                        var registered = await catalog.ReadNamespaceMemberAsync(birthId, deadline.Token);
                        Assert.AreEqual(targetPublicationHandoff is MirrorPulseTransferPublicationCheckpoint.AfterObservation
                            or MirrorPulseTransferPublicationCheckpoint.AfterRegistration, observation is not null);
                        Assert.AreEqual(targetPublicationHandoff == MirrorPulseTransferPublicationCheckpoint.AfterRegistration, registered is not null);
                        var originalStart = await catalog.ReadNamespaceBirthStartAsync(birthId, deadline.Token);
                        Assert.AreEqual(targetPublicationHandoff is not null, originalStart is not null);
                        if (targetPublicationHandoff == MirrorPulseTransferPublicationCheckpoint.AfterCreation)
                        {
                            Assert.AreEqual(2, originalStart!.Version);
                            Assert.IsTrue(File.Exists(Path.Combine(paths.SyncRootPath, "Archive", "moved.bin")));
                            await role.RunNamespaceOperationAsync(() =>
                            {
                                originalCreationBinding = MirrorPulseNativeBindingFixture.Read(paths.SyncRootPath,
                                    Path.Combine(paths.SyncRootPath, "Archive", "moved.bin"));
                                return Task.CompletedTask;
                            });
                        }
                        Assert.IsNull((await runtime.ReadNamespaceTransferAsync(operation, deadline.Token)).TargetPublication);
                        Assert.HasCount(2, await catalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                        string publicationTargetPath = Path.Combine(paths.SyncRootPath, "Archive", "moved.bin");
                        byte[] editedTarget = [9, 8, 7, 6];
                        if (editTargetBeforePublicationHandoff) await File.WriteAllBytesAsync(publicationTargetPath, editedTarget, deadline.Token);
                        if (retryBeforeSdkCreationUnderSameRole)
                        {
                            Assert.AreEqual(2, originalStart!.Version);
                            Assert.IsFalse(File.Exists(publicationTargetPath));
                            Assert.AreEqual(1, worker.Uploads);
                            Assert.AreEqual(0, worker.Deletes);
                            var continued = await runtime.PublishNamespaceTransferTargetAsync(operation, deadline.Token);
                            Assert.IsNotNull(continued.TargetPublication);
                            Assert.AreEqual(verified.TargetBirth, continued.TargetBirth);
                            Assert.AreEqual(originalStart, await catalog.ReadNamespaceBirthStartAsync(birthId, deadline.Token));
                            observation = await catalog.ReadNamespaceBirthObservationAsync(birthId, deadline.Token);
                            registered = await catalog.ReadNamespaceMemberAsync(birthId, deadline.Token);
                            Assert.IsNotNull(observation);
                            Assert.IsNotNull(registered);
                            Assert.AreEqual(observation.LocalObject, continued.TargetPublication.LocalObject);
                            Assert.AreEqual(1, publicationFaults);
                            Assert.AreEqual(1, worker.Uploads);
                            Assert.AreEqual(0, worker.Deletes);
                            Assert.HasCount(2, await catalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                        }
                        await runtime.DisposeAsync();
                        await catalog.DisposeAsync();

                        var retainedTargetBinding = originalCreationBinding;
                        if (replaceOriginalCreation)
                        {
                            Assert.IsNotNull(originalCreationBinding);
                            var identityPlan = verified.TargetBirth.Plan;
                            var specification = CloudFilePlaceholderSpec.CreateBuilder("moved.bin",
                                    new CloudPlaceholderIdentity(identityPlan.ItemId, identityPlan.RemoteId, identityPlan.RemoteRevision),
                                    identityPlan.Content!.Length)
                                .WithInSyncState(true).WithCollisionBehavior(CloudPlaceholderCollisionBehavior.Fail)
                                .WithInitialAvailability(CloudAvailabilityTarget.OnlineOnly).Build();
                            await role.RunNamespaceOperationAsync(async () =>
                            {
                                await using var replacementOwner = new MirrorPulseCloudFileSystemBuilder(paths).WithContentProvider(provider).Build();
                                await replacementOwner.StartAsync(deadline.Token);
                                var parent = replacementOwner.GetDirectory("Archive");
                                var originalRequest = new CloudPlaceholderCreationRequest(birthId, specification);
                                Assert.AreEqual(CloudPlaceholderCreationRecoveryStatus.Recovered,
                                    (await parent.RecoverPlaceholderCreationAsync(originalRequest, deadline.Token)).Status);
                                string originalSibling = Path.Combine(parent.FullPath, "retained-native-original.bin");
                                File.Move(publicationTargetPath, originalSibling);
                                Assert.AreEqual(originalCreationBinding, MirrorPulseNativeBindingFixture.Read(paths.SyncRootPath, originalSibling));
                                var created = await parent.CreatePlaceholdersAsync([specification], cancellationToken: deadline.Token);
                                created.ThrowIfAnyFailed();
                                Assert.IsTrue(created.Entries.Single().Progress.HasFlag(CloudPlaceholderCreationProgress.PlaceholderCreated));
                                retainedTargetBinding = MirrorPulseNativeBindingFixture.Read(paths.SyncRootPath, publicationTargetPath);
                                Assert.AreNotEqual(originalCreationBinding, retainedTargetBinding);
                                var replacement = await replacementOwner.GetFile(verified.TargetBirth.Birth.RelativePath).InspectAsync(deadline.Token);
                                CollectionAssert.AreEqual(specification.Identity.Encode(), replacement.PlaceholderIdentity.ToArray());
                                Assert.AreEqual(CloudPlaceholderCreationRecoveryStatus.Replaced,
                                    (await parent.RecoverPlaceholderCreationAsync(originalRequest, deadline.Token)).Status);
                            });
                        }

                        await using var reopenedCatalog = await MirrorPulseProductCatalog.OpenAsync(paths, deadline.Token);
                        await using var reopenedWork = new MirrorPulseNamespaceWorkAdmission([sourceRoot.RootId, targetRoot.RootId]);
                        worker.ExpectedNamespaceRole = nextRole.RoleSid;
                        var reopenedTransport = new MirrorPulseNormalUserWorkerTransport(nextRole, worker, worker, worker, worker, worker);
                        var reopenedFactory = new CfSharpMirrorPulseCloudRuntimeFactory(
                            provider: new MirrorPulseDemandProvider(router, reopenedTransport, namespaceWork: reopenedWork),
                            router: router, catalog: reopenedCatalog, mayDispatch: _ => true, scheduler: scheduler,
                            namespaceExecution: nextRole, namespaceActor: actor, namespaceWork: reopenedWork,
                            transfers: Services(reopenedTransport), initializeNamespaceOnStart: true);
                        await using var nextPublisher = reopenedFactory.Create(paths);
                        await nextPublisher.StartAsync(deadline.Token);
                        var retainedAfterHandoff = await nextPublisher.ReadNamespaceTransferAsync(operation, deadline.Token);
                        Assert.AreEqual(verified.TargetBirth, retainedAfterHandoff.TargetBirth);
                        if (failCreationStoreCommit || replaceOriginalCreation)
                        {
                            Assert.IsNull(await reopenedCatalog.ReadNamespaceBirthObservationAsync(birthId, deadline.Token));
                            Assert.IsNull(await reopenedCatalog.ReadNamespaceMemberAsync(birthId, deadline.Token));
                            Assert.IsNull(retainedAfterHandoff.TargetPublication);
                            Assert.AreEqual(originalStart, await reopenedCatalog.ReadNamespaceBirthStartAsync(birthId, deadline.Token));
                            var pending = (await reopenedCatalog.ReadNamespaceTransferStatusAsync(operation, deadline.Token))!;
                            Assert.AreEqual(new MirrorPulseTransferPendingTargetBinding(birthId, originalStart!.StartedAt), pending.PendingTargetBinding);
                            Assert.IsTrue(pending.RootsFenced);
                            Assert.IsFalse(reopenedWork.IsAdmitted(sourceRoot.RootId) || reopenedWork.IsAdmitted(targetRoot.RootId));
                            await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
                                await nextPublisher.PublishNamespaceTransferTargetAsync(operation, deadline.Token));
                            Assert.AreEqual(retainedAfterHandoff, await nextPublisher.ReadNamespaceTransferAsync(operation, deadline.Token));
                            await role.RunNamespaceOperationAsync(() =>
                            {
                                Assert.AreEqual(retainedTargetBinding, MirrorPulseNativeBindingFixture.Read(paths.SyncRootPath, publicationTargetPath));
                                if (replaceOriginalCreation)
                                    Assert.AreEqual(originalCreationBinding, MirrorPulseNativeBindingFixture.Read(paths.SyncRootPath,
                                        Path.Combine(paths.SyncRootPath, "Archive", "retained-native-original.bin")));
                                return Task.CompletedTask;
                            });
                            Assert.HasCount(2, await reopenedCatalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                            Assert.AreEqual(1, worker.Uploads);
                            Assert.AreEqual(0, worker.Deletes);
                            Assert.AreEqual(failCreationStoreCommit ? 1 : 0, projectionFault.Failures);
                            CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(sourcePath, deadline.Token));
                            return;
                        }
                        if (targetPublicationHandoff == MirrorPulseTransferPublicationCheckpoint.AfterCreation)
                        {
                            observation = await reopenedCatalog.ReadNamespaceBirthObservationAsync(birthId, deadline.Token);
                            Assert.IsNotNull(observation);
                            Assert.AreEqual(originalCreationBinding, observation.LocalObject);
                            Assert.AreEqual(originalStart, await reopenedCatalog.ReadNamespaceBirthStartAsync(birthId, deadline.Token));
                            Assert.IsNotNull(retainedAfterHandoff.TargetPublication);
                        }
                        Assert.AreEqual(observation, await reopenedCatalog.ReadNamespaceBirthObservationAsync(birthId, deadline.Token));
                        var registeredAfterHandoff = await reopenedCatalog.ReadNamespaceMemberAsync(birthId, deadline.Token);
                        if (registered is not null) Assert.AreEqual(registered, registeredAfterHandoff);
                        Assert.AreEqual(1, worker.Uploads);
                        Assert.AreEqual(0, worker.Deletes);
                        Assert.HasCount(2, await reopenedCatalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                        bool recoverStartedTarget = targetPublicationHandoff == MirrorPulseTransferPublicationCheckpoint.AfterStart &&
                            !retryBeforeSdkCreationUnderSameRole;
                        if (recoverStartedTarget)
                        {
                            Assert.AreEqual(originalStart, await reopenedCatalog.ReadNamespaceBirthStartAsync(birthId, deadline.Token));
                            Assert.IsNull(retainedAfterHandoff.TargetStartRecovery);
                            Assert.IsNull(observation);
                            Assert.IsFalse(File.Exists(publicationTargetPath));
                            await ExecuteTransferPublicationFixtureSqlAsync(paths, """
                                CREATE TRIGGER fail_target_recovery BEFORE UPDATE ON namespace_transfers
                                WHEN json_extract(CAST(NEW.payload AS TEXT),'$.TargetStartRecovery') IS NOT NULL
                                BEGIN SELECT RAISE(ABORT,'synthetic-target-recovery-gap'); END;
                                """, deadline.Token);
                            try
                            {
                                try
                                {
                                    await nextPublisher.PublishNamespaceTransferTargetAsync(operation, deadline.Token);
                                    Assert.Fail("Expected the original started-target admission to roll back.");
                                }
                                catch (Microsoft.Data.Sqlite.SqliteException error)
                                {
                                    StringAssert.Contains(error.Message, "synthetic-target-recovery-gap");
                                }
                                Assert.AreEqual(retainedAfterHandoff, await nextPublisher.ReadNamespaceTransferAsync(operation, deadline.Token));
                                Assert.AreEqual(originalStart, await reopenedCatalog.ReadNamespaceBirthStartAsync(birthId, deadline.Token));
                                Assert.IsNull(await reopenedCatalog.ReadNamespaceBirthObservationAsync(birthId, deadline.Token));
                                Assert.IsFalse(File.Exists(publicationTargetPath));
                                Assert.AreEqual(1, worker.Uploads);
                                Assert.AreEqual(0, worker.Deletes);
                                Assert.HasCount(2, await reopenedCatalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                                CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(sourcePath, deadline.Token));
                            }
                            finally
                            {
                                await ExecuteTransferPublicationFixtureSqlAsync(paths, "DROP TRIGGER fail_target_recovery;", CancellationToken.None);
                            }
                        }
                        if (editTargetBeforePublicationHandoff)
                        {
                            Assert.IsNull(retainedAfterHandoff.TargetPublication);
                            await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
                                await nextPublisher.PublishNamespaceTransferTargetAsync(operation, deadline.Token));
                            Assert.AreEqual(0, worker.Deletes);
                            CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(sourcePath, deadline.Token));
                            CollectionAssert.AreEqual(editedTarget, await File.ReadAllBytesAsync(publicationTargetPath, deadline.Token));
                            return;
                        }
                        if (handoffBeforeTargetBirthStart)
                        {
                            await ExecuteTransferPublicationFixtureSqlAsync(paths,
                                "CREATE TRIGGER fail_target_start BEFORE INSERT ON namespace_birth_starts BEGIN SELECT RAISE(ABORT,'synthetic-target-start-gap'); END;",
                                deadline.Token);
                            try
                            {
                                await Assert.ThrowsExactlyAsync<Microsoft.Data.Sqlite.SqliteException>(async () =>
                                    await nextPublisher.PublishNamespaceTransferTargetAsync(operation, deadline.Token));
                                Assert.AreEqual(retainedAfterHandoff, await nextPublisher.ReadNamespaceTransferAsync(operation, deadline.Token));
                                Assert.IsNull(await reopenedCatalog.ReadNamespaceBirthStartAsync(birthId, deadline.Token));
                                Assert.IsFalse(File.Exists(publicationTargetPath));
                                Assert.HasCount(2, await reopenedCatalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                            }
                            finally
                            {
                                await ExecuteTransferPublicationFixtureSqlAsync(paths, "DROP TRIGGER fail_target_start;", CancellationToken.None);
                            }
                        }
                        var published = await nextPublisher.PublishNamespaceTransferTargetAsync(operation, deadline.Token);
                        var publishedMember = await reopenedCatalog.ReadNamespaceMemberAsync(birthId, deadline.Token);
                        Assert.IsNotNull(publishedMember);
                        Assert.IsNotNull(published.TargetPublication);
                        if (handoffBeforeTargetBirthStart)
                        {
                            Assert.AreEqual(verified.TargetBirth, published.TargetBirth);
                            Assert.IsNotNull(published.TargetActivation);
                            var activation = published.TargetActivation;
                            Assert.AreEqual(nextRole.RoleSid.Value, activation.TargetParent.Context.Protection.RoleSid);
                            Assert.AreEqual(birthId, activation.BirthOperationId);
                            Assert.AreNotEqual(activation.SourceAuditId, activation.TargetAuditId);
                            var started = await reopenedCatalog.ReadNamespaceBirthStartAsync(birthId, deadline.Token);
                            Assert.IsNotNull(started);
                            Assert.AreEqual(started.StartedAt, activation.StartedAt);
                            observation = await reopenedCatalog.ReadNamespaceBirthObservationAsync(birthId, deadline.Token);
                        }
                        else if (recoverStartedTarget)
                        {
                            Assert.AreEqual(verified.TargetBirth, published.TargetBirth);
                            Assert.AreEqual(originalStart, await reopenedCatalog.ReadNamespaceBirthStartAsync(birthId, deadline.Token));
                            Assert.IsNull(published.TargetActivation);
                            var recovery = published.TargetStartRecovery;
                            Assert.IsNotNull(recovery);
                            Assert.AreEqual(originalStart!.StartedAt, recovery.StartedAt);
                            Assert.IsTrue(recovery.AdmittedAt >= originalStart.StartedAt);
                            Assert.AreEqual(nextRole.RoleSid.Value, recovery.TargetParent.Context.Protection.RoleSid);
                            Assert.AreNotEqual(recovery.SourceAuditId, recovery.TargetAuditId);
                            foreach (var (auditId, rootId) in new[] { (recovery.SourceAuditId, sourceRoot.RootId), (recovery.TargetAuditId, targetRoot.RootId) })
                            {
                                var audit = await reopenedCatalog.ReadNamespaceInitializationAsync(auditId, deadline.Token);
                                Assert.IsNotNull(audit);
                                Assert.AreEqual(operation, audit.FileTransferOperationId);
                                Assert.AreEqual(birthId, audit.FileTransferStartedBirthId);
                                Assert.AreEqual(rootId, audit.Roots.Single().RootId);
                            }
                            observation = await reopenedCatalog.ReadNamespaceBirthObservationAsync(birthId, deadline.Token);
                            Assert.IsNotNull(observation);
                            Assert.IsTrue(observation.ObservedAt >= recovery.AdmittedAt);
                        }
                        else
                            Assert.AreEqual(retainedAfterHandoff, published);
                        Assert.AreEqual(birthId, publishedMember.MemberId);
                        Assert.AreEqual(publishedMember.MemberId, published.TargetPublication.MemberId);
                        Assert.IsNotNull(observation);
                        Assert.AreEqual(observation.LocalObject, published.TargetPublication.LocalObject);
                        Assert.AreEqual(published, await nextPublisher.PublishNamespaceTransferTargetAsync(operation, deadline.Token));
                        Assert.AreEqual(1, worker.Uploads);
                        Assert.AreEqual(0, worker.Deletes);
                        Assert.HasCount(2, await reopenedCatalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                        await nextPublisher.RetireNamespaceTransferSourceAsync(operation, deadline.Token);
                        var completed = await nextPublisher.CompleteNamespaceTransferAsync(operation, deadline.Token);
                        Assert.AreEqual(published.TargetPublication, completed.TargetPublication);
                        Assert.AreEqual(prepared.JournalClaim, completed.JournalClaim);
                        Assert.IsNotNull(completed.Acknowledgement?.AcknowledgedAt);
                        Assert.AreEqual(1, worker.Deletes);
                        Assert.IsEmpty(await reopenedCatalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                        Assert.IsFalse(File.Exists(sourcePath));
                        CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(publicationTargetPath, deadline.Token));
                        if (handoffBeforeTargetBirthStart || recoverStartedTarget)
                        {
                            await nextPublisher.DisposeAsync();
                            await reopenedCatalog.DisposeAsync();
                            await using var completedCatalog = await MirrorPulseProductCatalog.OpenAsync(paths, deadline.Token);
                            Assert.AreEqual(completed, await completedCatalog.ReadNamespaceTransferAsync(operation, deadline.Token));
                        }
                        return;
                    }
                    IMirrorPulseCloudRuntime publishing = runtime; IMirrorPulseCloudRuntime? secondPublisher = null;
                    MirrorPulseNamespaceWorkAdmission? recoveryWork = null;
                    try
                    {
                        if (sameInstance && !deleteSource)
                        {
                            publicationCut = MirrorPulseTransferPublicationCheckpoint.AfterObservation;
                            await Assert.ThrowsExactlyAsync<IOException>(async () => await publishing.PublishNamespaceTransferTargetAsync(operation, deadline.Token));
                            var firstTarget = await catalog.ReadNamespaceBirthObservationAsync(verified.TargetBirth.Birth.OperationId, deadline.Token);
                            Assert.IsNotNull(firstTarget); Assert.IsNull(await catalog.ReadNamespaceMemberAsync(firstTarget.OperationId, deadline.Token));
                            Assert.HasCount(2, await catalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                            await runtime.DisposeAsync();
                            recoveryWork = new([sourceRoot.RootId, targetRoot.RootId]);
                            var recoveryFactory = new CfSharpMirrorPulseCloudRuntimeFactory(
                                provider: new MirrorPulseDemandProvider(router, transport, namespaceWork: recoveryWork), router: router, catalog: catalog, mayDispatch: _ => true,
                                scheduler: scheduler, namespaceExecution: role, namespaceActor: actor, namespaceWork: recoveryWork, transfers: Services(transport))
                            {
                                TransferPublicationCheckpoint = factory.TransferPublicationCheckpoint,
                                StateStoreDecorator = projectionFault.Wrap,
                                TransferJournalOwnerReady = ObserveJournalOwner,
                                TransferJournalReady = ObserveJournal
                            };
                            secondPublisher = recoveryFactory.Create(paths); publishing = secondPublisher; await publishing.StartAsync(deadline.Token);
                            publicationCut = MirrorPulseTransferPublicationCheckpoint.AfterRegistration;
                            await Assert.ThrowsExactlyAsync<IOException>(async () => await publishing.PublishNamespaceTransferTargetAsync(operation, deadline.Token));
                            Assert.IsNotNull(await catalog.ReadNamespaceMemberAsync(firstTarget.OperationId, deadline.Token));
                            Assert.AreEqual(firstTarget, await catalog.ReadNamespaceBirthObservationAsync(firstTarget.OperationId, deadline.Token));
                            await ExecuteTransferPublicationFixtureSqlAsync(paths,
                                "CREATE TRIGGER fail_transfer_publication BEFORE UPDATE ON namespace_transfers BEGIN SELECT RAISE(ABORT,'synthetic-publication-gap'); END;", deadline.Token);
                            try
                            {
                                await Assert.ThrowsExactlyAsync<Microsoft.Data.Sqlite.SqliteException>(async () =>
                                    await publishing.PublishNamespaceTransferTargetAsync(operation, deadline.Token));
                                Assert.IsNull((await catalog.ReadNamespaceTransferAsync(operation, deadline.Token))!.TargetPublication);
                            }
                            finally { await ExecuteTransferPublicationFixtureSqlAsync(paths, "DROP TRIGGER fail_transfer_publication;", CancellationToken.None); }
                        }
                        verified = await publishing.PublishNamespaceTransferTargetAsync(operation, deadline.Token);
                        NoteTransferStage("TargetPublished");
                        Assert.IsNotNull(verified.TargetPublication);
                        Assert.IsNotNull(verified.TargetBirth);
                        Assert.AreEqual(verified.TargetBirth.Birth.OperationId, verified.TargetPublication.MemberId);
                        Assert.AreEqual(targetIdentity.ItemId, verified.TargetPublication.ItemId);
                        Assert.AreNotEqual(member.LocalObject, verified.TargetPublication.LocalObject);
                        Assert.AreEqual(verified, await publishing.PublishNamespaceTransferTargetAsync(operation, deadline.Token));
                        string nativeTarget = Path.Combine(paths.SyncRootPath, "Archive", "moved.bin");
                        var targetBefore = await publishing.InspectNamespaceMemberAsync("Archive/moved.bin", false, deadline.Token);
                        var protection = await catalog.ReadNamespaceMemberProtectionSnapshotAsync(verified.TargetPublication.MemberId, deadline.Token);
                        Assert.IsNotNull(protection);
                        int beforeHydration = Volatile.Read(ref worker.RangeReads);
                        // Read outside the actor and instance gates: the real SDK callback must be able
                        // to reach the normal-user Worker range transport. Empty files need no fetch.
                        byte[] nativeBytes = await File.ReadAllBytesAsync(nativeTarget, deadline.Token);
                        CollectionAssert.AreEqual(bytes, nativeBytes);
                        Assert.AreEqual(verified.Plan.Sha256, Convert.ToHexString(SHA256.HashData(nativeBytes)));
                        if (bytes.Length != 0) Assert.IsGreaterThan(beforeHydration, Volatile.Read(ref worker.RangeReads));
                        else
                        {
                            Assert.AreEqual(beforeHydration, Volatile.Read(ref worker.RangeReads));
                            if (recoveryWork is not null) Assert.IsFalse(recoveryWork.IsAdmitted(targetRoot.RootId), "An empty-file read cannot reopen the recovered root.");
                        }
                        NoteTransferStage("TargetHydrated");
                        var targetAfter = await publishing.InspectNamespaceMemberAsync("Archive/moved.bin", false, deadline.Token);
                        Assert.AreEqual(targetBefore.MemberId, targetAfter.MemberId); Assert.AreEqual(verified.TargetPublication.MemberId, targetAfter.MemberId);
                        Assert.AreEqual(targetBefore.ActualParentMemberId, targetAfter.ActualParentMemberId);
                        Assert.AreEqual(targetBefore.NativeItemId, targetAfter.NativeItemId); Assert.AreEqual(targetIdentity.ItemId, targetAfter.NativeItemId);
                        Assert.AreEqual(protection, await catalog.ReadNamespaceMemberProtectionSnapshotAsync(targetAfter.MemberId, deadline.Token));
                        string actualDacl = new FileInfo(nativeTarget).GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access);
                        Assert.IsTrue(MirrorPulseNamespacePermissionDescriptor.MatchesNativeReadback(protection.ExpectedDacl, actualDacl));
                        Assert.AreEqual(verified, await publishing.PublishNamespaceTransferTargetAsync(operation, deadline.Token));
                        if (localOnlyBackendScenario is not null)
                        {
                            Assert.IsNull(verified.Plan.SourceRemoteRevision);
                            if (localOnlyBackendScenario == "occupied-after-copy")
                            {
                                worker.LocalOnlySourceListedRemotely = true;
                                await Assert.ThrowsExactlyAsync<IOException>(async () =>
                                    await publishing.RetireNamespaceTransferSourceAsync(operation, deadline.Token));
                                Assert.IsNull(await catalog.ReadNamespaceRetirementAsync(verified.Plan.DeleteOperationId, deadline.Token));
                                Assert.IsNull((await publishing.ReadNamespaceTransferAsync(operation, deadline.Token)).SourceAbsence);
                                Assert.AreEqual(1, worker.Uploads);
                                Assert.AreEqual(0, worker.Deletes);
                                Assert.HasCount(2, await catalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                                CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(sourcePath, deadline.Token));
                                return;
                            }
                            if (localOnlyBackendScenario == "occupied-after-retirement-start")
                            {
                                await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
                                    await publishing.RetireNamespaceTransferSourceAsync(operation, deadline.Token));
                                Assert.AreEqual(1, retirementFaults);
                                var pending = await catalog.ReadNamespaceRetirementAsync(verified.Plan.DeleteOperationId, deadline.Token);
                                Assert.IsNotNull(pending?.StartedAt);
                                var priorAbsence = (await publishing.ReadNamespaceTransferAsync(operation, deadline.Token)).SourceAbsence;
                                Assert.IsNotNull(priorAbsence);
                                worker.LocalOnlySourceListedRemotely = true;
                                await Assert.ThrowsExactlyAsync<IOException>(async () =>
                                    await publishing.RetireNamespaceTransferSourceAsync(operation, deadline.Token));
                                Assert.AreEqual(pending, await catalog.ReadNamespaceRetirementAsync(verified.Plan.DeleteOperationId, deadline.Token));
                                Assert.AreEqual(priorAbsence, (await publishing.ReadNamespaceTransferAsync(operation, deadline.Token)).SourceAbsence);
                                Assert.HasCount(2, await catalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                                Assert.AreEqual(0, nativeDeleteCalls);
                                Assert.AreEqual(0, worker.Deletes);
                                CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(sourcePath, deadline.Token));
                                worker.LocalOnlySourceListedRemotely = false;
                            }
                            var localRetirement = await publishing.RetireNamespaceTransferSourceAsync(operation, deadline.Token);
                            Assert.AreEqual(MirrorPulseNamespaceRetirementPhase.Completed, localRetirement.Phase);
                            Assert.IsFalse(File.Exists(sourcePath));
                            Assert.AreEqual(0, worker.Deletes);
                            var completed = await publishing.CompleteNamespaceTransferAsync(operation, deadline.Token);
                            Assert.IsNull(completed.SourceDeletion);
                            Assert.IsNotNull(completed.SourceAbsence);
                            Assert.AreEqual(completed.SourceAbsence.ObservedAt, localRetirement.Intent.TransferEntry!.SourceAbsenceObservedAt);
                            Assert.IsNull(localRetirement.Intent.TransferEntry.SourceDeleteAcceptedAt);
                            Assert.AreEqual(verified.JournalClaim, completed.JournalClaim);
                            Assert.IsNotNull(completed.Acknowledgement?.AcknowledgedAt);
                            Assert.IsEmpty(await catalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                            Assert.AreEqual(1, worker.Uploads);
                            Assert.AreEqual(1, nativeDeleteCalls);
                            if (nestedSource)
                                Assert.IsTrue(Directory.Exists(Path.Combine(paths.SyncRootPath, "Docs", nestedSourceDirectory)));
                            var remaining = await ReadTransferOriginalJournalIdsAsync(journal, deadline.Token);
                            foreach (var change in completed.JournalClaim!.Members)
                                Assert.IsFalse(remaining.Contains(change.OperationId));
                            CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(nativeTarget, deadline.Token));
                            return;
                        }
                        if (acceptDeleteBeforePublishedHandoff is { } acceptDeleteBeforeHandoff)
                        {
                            var originalClaim = verified.JournalClaim;
                            Assert.IsNotNull(originalClaim);
                            Assert.IsNotEmpty(originalClaim.Members);
                            Assert.IsNull(verified.SourceDeletion);
                            Assert.IsNull(verified.Acknowledgement);
                            MirrorPulseNamespaceRetirement? originalRetirement = null;
                            if (retireBeforePublishedHandoff)
                            {
                                if (retirementFault is null)
                                {
                                    originalRetirement = await publishing.RetireNamespaceTransferSourceAsync(operation, deadline.Token);
                                    Assert.AreEqual(MirrorPulseNamespaceRetirementPhase.Completed, originalRetirement.Phase);
                                }
                                else
                                {
                                    await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
                                        await publishing.RetireNamespaceTransferSourceAsync(operation, deadline.Token));
                                    Assert.AreEqual(1, retirementFaults);
                                    originalRetirement = await catalog.ReadNamespaceRetirementAsync(verified.Plan.DeleteOperationId, deadline.Token);
                                    Assert.IsNotNull(originalRetirement?.TransferSourceProjection);
                                    Assert.AreEqual(retirementFault == "after-receipt" ? MirrorPulseNamespaceRetirementPhase.NativeDeleted :
                                        MirrorPulseNamespaceRetirementPhase.Prepared, originalRetirement.Phase);
                                }
                                Assert.AreEqual(1, worker.Deletes);
                                Assert.AreEqual(retirementFault == "before-native", File.Exists(sourcePath));
                                verified = await publishing.ReadNamespaceTransferAsync(operation, deadline.Token);
                                Assert.IsNull(verified.Acknowledgement);
                                if (loseAcknowledgementReturn)
                                {
                                    await Assert.ThrowsExactlyAsync<IOException>(async () =>
                                        await publishing.CompleteNamespaceTransferAsync(operation, deadline.Token));
                                    verified = await publishing.ReadNamespaceTransferAsync(operation, deadline.Token);
                                    Assert.IsNotNull(verified.Acknowledgement);
                                    Assert.IsNull(verified.Acknowledgement.AcknowledgedAt);
                                }
                            }
                            else if (acceptDeleteBeforeHandoff)
                            {
                                verified = await publishing.DeleteNamespaceTransferSourceAsync(operation, deadline.Token);
                                Assert.IsNotNull(verified.SourceDeletion?.AcceptedAt);
                                Assert.AreEqual(1, worker.Deletes);
                                CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(sourcePath, deadline.Token));
                            }
                            Assert.HasCount(2, await catalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                            await runtime.DisposeAsync();
                            await catalog.DisposeAsync();

                            await using var reopenedCatalog = await MirrorPulseProductCatalog.OpenAsync(paths, deadline.Token);
                            await using var reopenedWork = new MirrorPulseNamespaceWorkAdmission([sourceRoot.RootId, targetRoot.RootId]);
                            worker.ExpectedNamespaceRole = nextRole.RoleSid;
                            var reopenedTransport = new MirrorPulseNormalUserWorkerTransport(nextRole, worker, worker, worker, worker, worker);
                            MirrorPulseCfSharpStateSession? reopenedState = null;
                            var reopenedFactory = new CfSharpMirrorPulseCloudRuntimeFactory(
                                provider: new MirrorPulseDemandProvider(router, reopenedTransport, namespaceWork: reopenedWork),
                                router: router, catalog: reopenedCatalog, mayDispatch: _ => true, scheduler: scheduler,
                                namespaceExecution: nextRole, namespaceActor: actor, namespaceWork: reopenedWork,
                                transfers: Services(reopenedTransport), initializeNamespaceOnStart: true)
                            { StateStoreDecorator = owner => { reopenedState = (MirrorPulseCfSharpStateSession)owner; return owner; } };
                            await using var afterPublication = reopenedFactory.Create(paths);
                            await afterPublication.StartAsync(deadline.Token);
                            Assert.AreEqual(verified, await afterPublication.PublishNamespaceTransferTargetAsync(operation, deadline.Token));
                            Assert.HasCount(2, await reopenedCatalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                            Assert.IsNotNull(reopenedState);
                            await using (var originalOperations = await reopenedState.OpenStore.BeginTransactionAsync(deadline.Token))
                            {
                                foreach (var change in originalClaim.Members)
                                    Assert.AreEqual(!loseAcknowledgementReturn,
                                        await originalOperations.Operations.GetAsync(change.OperationId, deadline.Token) is not null);
                                await originalOperations.RollbackAsync(deadline.Token);
                            }

                            var lateRetirement = await afterPublication.RetireNamespaceTransferSourceAsync(operation, deadline.Token);
                            Assert.AreEqual(MirrorPulseNamespaceRetirementPhase.Completed, lateRetirement.Phase);
                            if (originalRetirement is not null && retirementFault is not null)
                            {
                                Assert.AreEqual(originalRetirement.Intent, lateRetirement.Intent);
                                Assert.AreEqual(originalRetirement.StartedAt, lateRetirement.StartedAt);
                                Assert.AreEqual(originalRetirement.TransferSourceProjection, lateRetirement.TransferSourceProjection);
                                if (originalRetirement.TransferReceipt is not null)
                                    Assert.AreEqual(originalRetirement.TransferReceipt, lateRetirement.TransferReceipt);
                                if (retirementFault == "before-native")
                                {
                                    Assert.AreEqual(nextRole.RoleSid.Value, lateRetirement.TransferContinuation?.Recovery.RoleSid);
                                    await using var tombstoneRead = await reopenedState.OpenStore.BeginTransactionAsync(deadline.Token);
                                    var effective = lateRetirement.CurrentTransferSourceProjection!;
                                    var actual = await tombstoneRead.Items.GetByItemIdAsync(effective.ItemId, deadline.Token);
                                    Assert.IsNotNull(actual);
                                    Assert.IsTrue(actual.IsTombstone);
                                    Assert.AreEqual(effective.OfficialLocalFileId, actual.LocalFileId);
                                    if (originalRetirement.TransferSourceProjection!.OfficialLocalFileId is null)
                                        Assert.IsNotNull(lateRetirement.RecoveredTransferOfficialLocalFileId);
                                    else
                                        Assert.IsNull(lateRetirement.RecoveredTransferOfficialLocalFileId);
                                    await tombstoneRead.RollbackAsync(deadline.Token);
                                }
                            }
                            else if (originalRetirement is not null)
                                Assert.AreEqual(originalRetirement, lateRetirement);
                            else
                            {
                                Assert.AreEqual(5, lateRetirement.Intent.TransferEntry!.Version);
                                Assert.AreEqual(nextRole.RoleSid.Value, lateRetirement.Intent.RoleSid);
                                Assert.IsNotNull(lateRetirement.Intent.TransferEntry.RecoveredSourceParent);
                                Assert.IsNotNull(lateRetirement.Intent.TransferEntry.RecoveredTargetParent);
                            }
                            Assert.AreEqual(1, worker.Uploads);
                            Assert.AreEqual(1, worker.Deletes);
                            Assert.IsFalse(File.Exists(sourcePath));
                            Assert.HasCount(2, await reopenedCatalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                            var completed = await afterPublication.CompleteNamespaceTransferAsync(operation, deadline.Token);
                            Assert.AreEqual(verified.Plan, completed.Plan);
                            Assert.AreEqual(verified.TargetBirth, completed.TargetBirth);
                            Assert.AreEqual(verified.TargetPublication, completed.TargetPublication);
                            Assert.AreEqual(originalClaim, completed.JournalClaim);
                            if (acceptDeleteBeforeHandoff || originalRetirement is not null)
                                Assert.AreEqual(verified.SourceDeletion, completed.SourceDeletion);
                            else
                                Assert.AreEqual(2, completed.SourceDeletion!.Version);
                            var completedAcknowledgement = completed.Acknowledgement;
                            Assert.IsNotNull(completedAcknowledgement);
                            Assert.IsNotNull(completedAcknowledgement.AcknowledgedAt);
                            if (loseAcknowledgementReturn)
                                Assert.AreEqual(verified.Acknowledgement, completedAcknowledgement with { AcknowledgedAt = null });
                            else if (originalRetirement is not null)
                                Assert.AreEqual(2, completedAcknowledgement.Version);
                            Assert.IsEmpty(await reopenedCatalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                            Assert.IsTrue(reopenedWork.IsAdmitted(sourceRoot.RootId));
                            Assert.IsTrue(reopenedWork.IsAdmitted(targetRoot.RootId));
                            await using (var remaining = await reopenedState.OpenStore.BeginTransactionAsync(deadline.Token))
                            {
                                foreach (var change in originalClaim.Members)
                                    Assert.IsNull(await remaining.Operations.GetAsync(change.OperationId, deadline.Token));
                                await remaining.RollbackAsync(deadline.Token);
                            }
                            CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(nativeTarget, deadline.Token));
                            return;
                        }
                        if (deleteSource)
                        {
                            async Task ExecuteSourcePhase()
                            {
                                if (retireLocal) _ = await publishing.RetireNamespaceTransferSourceAsync(operation, deadline.Token);
                                else _ = await publishing.DeleteNamespaceTransferSourceAsync(operation, deadline.Token);
                            }
                            Assert.AreEqual("source-v1", verified.Plan.SourceRemoteRevision);
                            await using (var writer = new FileStream(sourcePath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                                await Assert.ThrowsExactlyAsync<IOException>(ExecuteSourcePhase);
                            Assert.IsNull((await catalog.ReadNamespaceTransferAsync(operation, deadline.Token))!.SourceDeletion);
                            using (var mappingInput = new FileStream(sourcePath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
                            using (var mapping = MemoryMappedFile.CreateFromFile(mappingInput, null, Math.Max(1, bytes.Length), MemoryMappedFileAccess.ReadWrite,
                                HandleInheritability.None, leaveOpen: true))
                            using (var view = mapping.CreateViewAccessor())
                            {
                                mappingInput.Dispose();
                                await Assert.ThrowsExactlyAsync<IOException>(ExecuteSourcePhase);
                            }
                            Assert.AreEqual(0, worker.Deletes);
                            Assert.IsNull((await catalog.ReadNamespaceTransferAsync(operation, deadline.Token))!.SourceDeletion);
                            worker.DeleteInspection = () => Assert.ThrowsExactly<IOException>(() =>
                            { using var queued = new FileStream(sourcePath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete); });
                            worker.LoseDeleteReply = sameInstance && !retireLocal;
                            if (retireLocal)
                            {
                                MirrorPulseNamespaceRetirement? interrupted = null;
                                if (retirementFault is not null)
                                {
                                    if (retirementFault is "native-receipt-write" or "name-settlement-write")
                                        await Assert.ThrowsExactlyAsync<Microsoft.Data.Sqlite.SqliteException>(async () => await publishing.RetireNamespaceTransferSourceAsync(operation, deadline.Token));
                                    else
                                        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await publishing.RetireNamespaceTransferSourceAsync(operation, deadline.Token));
                                    interrupted = await catalog.ReadNamespaceRetirementAsync(verified.Plan.DeleteOperationId, deadline.Token);
                                    Assert.IsNotNull(interrupted); Assert.IsNotNull(interrupted.StartedAt);
                                    Assert.AreEqual(nativeBefore.ItemId, interrupted.StartedItemId);
                                    AssertOriginalTransferSourceProjection(interrupted, originalOfficialSource!, member.LocalObject);
                                    bool receiptPersisted = retirementFault is "after-receipt" or "name-settlement-write";
                                    Assert.AreEqual(receiptPersisted ? MirrorPulseNamespaceRetirementPhase.NativeDeleted : MirrorPulseNamespaceRetirementPhase.Prepared, interrupted.Phase);
                                    Assert.AreEqual(receiptPersisted, interrupted.TransferReceipt is not null);
                                    Assert.AreEqual(member, await catalog.ReadNamespaceMemberChildAsync(verified.Plan.SourceParent.Context.Member.MemberId, "original.bin", deadline.Token));
                                    Assert.HasCount(2, await catalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                                    Assert.AreEqual(1, worker.Deletes); Assert.AreEqual(1, worker.Uploads);
                                    if (retirementFault == "before-native") CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(sourcePath, deadline.Token));
                                    else Assert.IsFalse(File.Exists(sourcePath));
                                    if (sqlFaultArmed)
                                    {
                                        retirementFaults++;
                                        await ExecuteTransferPublicationFixtureSqlAsync(paths, "DROP TRIGGER fail_transfer_retirement_boundary;", deadline.Token);
                                    }
                                    await publishing.DisposeAsync();
                                    recoveryWork = new([sourceRoot.RootId, targetRoot.RootId]);
                                    var recoveryFactory = new CfSharpMirrorPulseCloudRuntimeFactory(
                                        provider: new MirrorPulseDemandProvider(router, transport, namespaceWork: recoveryWork), router: router, catalog: catalog, mayDispatch: _ => true,
                                        scheduler: scheduler, namespaceExecution: role, namespaceActor: actor, namespaceWork: recoveryWork, transfers: Services(transport))
                                    { TransferSourceRetirementCheckpoint = RetirementCheckpoint, TransferJournalReady = ObserveJournal };
                                    secondPublisher = recoveryFactory.Create(paths); publishing = secondPublisher; await publishing.StartAsync(deadline.Token);
                                }
                                retired = await publishing.RetireNamespaceTransferSourceAsync(operation, deadline.Token);
                                Assert.AreEqual(1, nativeDeleteCalls); Assert.AreEqual(retirementFault is null ? 0 : 1, retirementFaults);
                                if (interrupted is not null)
                                {
                                    Assert.AreEqual(interrupted.StartedAt, retired.StartedAt);
                                    Assert.AreEqual(interrupted.StartedItemId, retired.StartedItemId);
                                    Assert.AreEqual(interrupted.TransferSourceProjection, retired.TransferSourceProjection);
                                    if (interrupted.TransferReceipt is not null) Assert.AreEqual(interrupted.TransferReceipt, retired.TransferReceipt);
                                }
                                Assert.AreEqual(MirrorPulseNamespaceRetirementPhase.Completed, retired.Phase);
                                Assert.AreEqual(retired, await publishing.RetireNamespaceTransferSourceAsync(operation, deadline.Token));
                                verified = (await catalog.ReadNamespaceTransferAsync(operation, deadline.Token))!;
                                Assert.IsFalse(File.Exists(sourcePath));
                                Assert.IsNotNull(retired.TransferReceipt); Assert.AreEqual(nativeBefore.ItemId, retired.StartedItemId);
                                AssertOriginalTransferSourceProjection(retired, originalOfficialSource!, member.LocalObject);
                                Assert.IsNull(await catalog.ReadNamespaceMemberChildAsync(verified.Plan.SourceParent.Context.Member.MemberId, "original.bin", deadline.Token));
                            }
                            else if (sameInstance)
                            {
                                await Assert.ThrowsExactlyAsync<IOException>(async () => await publishing.DeleteNamespaceTransferSourceAsync(operation, deadline.Token));
                                verified = (await catalog.ReadNamespaceTransferAsync(operation, deadline.Token))!;
                                Assert.IsNotNull(verified.SourceDeletion); Assert.IsNull(verified.SourceDeletion.AcceptedAt);
                                await Assert.ThrowsExactlyAsync<MirrorPulseMutationAmbiguousException>(async () => await publishing.DeleteNamespaceTransferSourceAsync(operation, deadline.Token));
                            }
                            else
                            {
                                verified = await publishing.DeleteNamespaceTransferSourceAsync(operation, deadline.Token);
                                Assert.IsNotNull(verified.SourceDeletion!.AcceptedAt);
                                Assert.AreEqual(verified, await publishing.DeleteNamespaceTransferSourceAsync(operation, deadline.Token));
                            }
                            Assert.AreEqual(1, worker.Deletes); Assert.IsTrue(worker.SourceDeleted);
                            Assert.HasCount(2, await catalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                            if (!retireLocal)
                            {
                                CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(sourcePath, deadline.Token));
                                Assert.IsNull(await catalog.ReadNamespaceRetirementAsync(verified.Plan.DeleteOperationId, deadline.Token));
                            }
                        }
                        var pendingOriginals = await ReadTransferOriginalJournalIdsAsync(currentJournal ??
                            throw new AssertFailedException("The active transfer owner lost its public journal."), deadline.Token);
                        foreach (Guid originalId in originalContentIds) Assert.IsTrue(pendingOriginals.Contains(originalId));
                        Assert.AreEqual(accepted.JournalClaim, (await catalog.ReadNamespaceTransferAsync(operation, deadline.Token))!.JournalClaim);
                        if (completeOriginals)
                        {
                            (verified, secondPublisher) = await CompleteNativeTransferWithRecoveryAsync(publishing, CreateAcknowledgementRecoveryOwner, catalog, paths,
                                verified, () => currentJournal!, () => currentState!.OpenStore, () => currentJournalSource!,
                                ReconcileCurrentJournalAsync, work, worker, acknowledgementFault, deadline.Token);
                            publishing = secondPublisher;
                        }
                    }
                    finally
                    {
                        if (secondPublisher is not null) await secondPublisher.DisposeAsync();
                        if (recoveryWork is not null) await recoveryWork.DisposeAsync();
                    }
                    Assert.AreEqual(sameInstance && !deleteSource ? 2 : 0, publicationFaults);
                    Assert.AreEqual(1, worker.Uploads); Assert.AreEqual(deleteSource ? 1 : 0, worker.Deletes); Assert.AreEqual(0, provider.Reads);
                    if (retireLocal) Assert.IsFalse(File.Exists(sourcePath));
                    else CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(sourcePath, deadline.Token));
                    string targetPath = Path.Combine(paths.SyncRootPath, "Archive", "moved.bin");
                    Assert.IsTrue(File.Exists(targetPath)); Assert.AreEqual(completeOriginals ? TransferAcknowledgementLaterTarget.LongLength : bytes.LongLength,
                        new FileInfo(targetPath).Length);
                    AssertTransferAccess(targetPath, preserveOriginalAccess);
                    Assert.AreEqual(member, await catalog.ReadNamespaceMemberAsync(member.MemberId, deadline.Token));
                    Assert.HasCount(completeOriginals ? 0 : 2, await catalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                    await using var input = await new MirrorPulseLocalTransferContentStore(paths).OpenLeaseAsync(prepared.Plan, deadline.Token);
                    CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(input.Data.Name, deadline.Token));
                }
                NoteTransferStage("OriginalRuntimeStopped");
                Assert.IsNotNull(originalJournal); Assert.IsFalse(originalJournal.IsStarted);
                if (retireLocal)
                {
                    await using var official = await MirrorPulseCfSharpStateStoreFactory.Create(paths).OpenAsync(new(paths.SyncRootPath), deadline.Token);
                    await using var read = await official.BeginTransactionAsync(deadline.Token);
                    var originalItem = await read.Items.GetByItemIdAsync(retired!.TransferReceipt!.OfficialItemId, deadline.Token);
                    Assert.IsNotNull(originalItem); Assert.IsTrue(originalItem.IsTombstone);
                    Assert.AreEqual(nativeBefore.ItemId, originalItem.ItemId);
                    Assert.AreEqual(originalOfficialFileId, originalItem.LocalFileId);
                    MirrorPulseNamespaceTransferCoordinator.RequireOriginalSourceProjection(retired.TransferSourceProjection!, originalItem, tombstone: true);
                    var originalBinding = nativeBefore.LocalBinding ?? throw new AssertFailedException("The original native source binding was missing.");
                    Assert.AreEqual(new MirrorPulseLocalFileBinding(originalBinding.VolumeSerialNumber,
                        originalBinding.SyncRootFileId, originalBinding.LocalFileId), retired.TransferReceipt.LocalObject);
                    await read.RollbackAsync(deadline.Token);
                }
                NoteTransferStage("OriginalCatalogClose");
                await catalog.DisposeAsync();
                NoteTransferStage("ReopenCatalogBegin");
                await using var nextCatalog = await MirrorPulseProductCatalog.OpenAsync(paths, deadline.Token);
                NoteTransferStage("ReopenCatalogOpened");
                var nextTransport = new MirrorPulseNormalUserWorkerTransport(nextRole, worker, worker, worker, worker, worker);
                await using var nextWork = new MirrorPulseNamespaceWorkAdmission([sourceRoot.RootId, targetRoot.RootId]);
                var nextFactory = new CfSharpMirrorPulseCloudRuntimeFactory(router: router, catalog: nextCatalog, mayDispatch: _ => false,
                    scheduler: scheduler, namespaceExecution: nextRole, namespaceActor: actor, namespaceWork: completeOriginals ? nextWork : work,
                    transfers: Services(nextTransport));
                await using var reopened = nextFactory.Create(paths); await reopened.StartAsync(deadline.Token);
                NoteTransferStage("ReopenedRuntimeStarted");
                int beforeOfflineRead = Volatile.Read(ref worker.RangeReads);
                string publishedTarget = Path.Combine(paths.SyncRootPath, "Archive", "moved.bin");
                CollectionAssert.AreEqual(completeOriginals ? TransferAcknowledgementLaterTarget : bytes, await File.ReadAllBytesAsync(publishedTarget, deadline.Token));
                Assert.AreEqual(beforeOfflineRead, Volatile.Read(ref worker.RangeReads), "A restarted offline Host must retain all original target bytes.");
                var reopenedTarget = await reopened.InspectNamespaceMemberAsync("Archive/moved.bin", false, deadline.Token);
                Assert.AreEqual(verified.TargetPublication!.MemberId, reopenedTarget.MemberId);
                Assert.AreEqual(verified.TargetPublication.ItemId, reopenedTarget.NativeItemId);
                byte[] later = [7, 8, 9]; if (!retireLocal) await File.WriteAllBytesAsync(sourcePath, later, deadline.Token);
                byte[] targetLater = [11, 12, 13, 14]; await File.WriteAllBytesAsync(publishedTarget, targetLater, deadline.Token);
                Assert.AreEqual(verified, await reopened.PrepareNamespaceTransferAsync(operation, member.MemberId, target.MemberId, "moved.bin", deadline.Token));
                Assert.AreEqual(verified, await reopened.CopyNamespaceTransferAsync(operation, deadline.Token));
                Assert.AreEqual(verified, await reopened.VerifyNamespaceTransferTargetAsync(operation, deadline.Token));
                Assert.AreEqual(verified, await reopened.PrepareNamespaceTransferTargetBirthAsync(operation, deadline.Token));
                Assert.AreEqual(verified, await reopened.PublishNamespaceTransferTargetAsync(operation, deadline.Token));
                Assert.AreEqual(verified, await reopened.ReadNamespaceTransferAsync(operation, deadline.Token));
                if (deleteSource)
                {
                    if (retireLocal) Assert.AreEqual(retired, await reopened.RetireNamespaceTransferSourceAsync(operation, deadline.Token));
                    else if (sameInstance) await Assert.ThrowsExactlyAsync<MirrorPulseMutationAmbiguousException>(async () => await reopened.DeleteNamespaceTransferSourceAsync(operation, deadline.Token));
                    else Assert.AreEqual(verified, await reopened.DeleteNamespaceTransferSourceAsync(operation, deadline.Token));
                }
                if (completeOriginals)
                {
                    Assert.AreEqual(verified, await reopened.CompleteNamespaceTransferAsync(operation, deadline.Token));
                    Assert.IsFalse(nextWork.IsAdmitted(sourceRoot.RootId)); Assert.IsFalse(nextWork.IsAdmitted(targetRoot.RootId));
                }
                Assert.AreEqual(1, worker.Uploads); Assert.AreEqual(deleteSource ? 1 : 0, worker.Deletes);
                if (retireLocal) Assert.IsFalse(File.Exists(sourcePath));
                else CollectionAssert.AreEqual(later, await File.ReadAllBytesAsync(sourcePath, deadline.Token));
                CollectionAssert.AreEqual(targetLater, await File.ReadAllBytesAsync(publishedTarget, deadline.Token));
                Assert.HasCount(completeOriginals ? 0 : 2, await nextCatalog.ReadNamespaceDispatchFencedRootsAsync(deadline.Token));
                if (!retireLocal) TestContext.WriteLine($"HostTransfer: sameInstance={sameInstance}; originalBinding=True; privateWholeBytes=True; originalCopyReceipt=True; targetWholeReadback=True; distinctTargetBirthPrepared=True; nativeTargetPublished=True; onlineOnlyPublication=True; nativeTargetWholeBytesVerified=True; targetRangeRpcReads={Volatile.Read(ref worker.RangeReads)}; offlineReopenWholeBytes=True; nativeIdentityAndDaclRetained=True; closedRootReopened=False; ordinaryDeleteAccess={preserveOriginalAccess}; sdkProjectionFailure={projectionFault.Failures}; knownBindingRecovery={!deleteSource}; registrationResponseLoss={sameInstance && !deleteSource}; publicationWriteFailure={sameInstance && !deleteSource}; normalUserRpc=True; sourceRetired=False; bothFences=True; newRoleHistoricalReplay=True; laterSourceAndTargetEditsRetained=True; actualWorkerProcess=False; controlCliIntegrated=False.");
                if (deleteSource && !retireLocal) TestContext.WriteLine($"HostTransferSourceDelete: sameInstance={sameInstance}; originalConditionalRevision=True; existingWriterRejected=True; writableMappingInputClosedRejected=True; queuedWriterRejectedDuringRpc=True; remoteDeleted=True; acceptanceRetained={!sameInstance}; unknownOutcomeNotRedispatched={sameInstance}; localSourceRetired=False; originalJournalAcknowledged=False; bothFences=True; normalUserRpc=True; actualWorkerProcess=False; controlCliIntegrated=False.");
                if (retireLocal && !completeOriginals) TestContext.WriteLine($"HostTransferSourceRetirement: sameInstance={sameInstance}; originalSdkItemTombstone=True; originalNativeBinding=True; sameDataGuardThroughRemoteAndLocalDelete=True; originalSourceNameSettled=True; privateWholeBytesRetained=True; targetWholeBytesRetained=True; existingWriterAndMappingRejected=True; queuedWriterRejectedDuringRpc=True; remoteDeleteCalls=1; newRoleOfflineCompletedReplay=True; laterTargetEditsRetained=True; bothFences=True; originalJournalAcknowledged=False; actualWorkerProcess=False; controlCliIntegrated=False.");
                if (completeOriginals) TestContext.WriteLine($"HostTransferOriginalAcknowledgement: sameInstance={sameInstance}; originalSdkApiActuallyInvoked=True; sourceRevisionNull=True; firstStartImmutable=True; beforeSdkInterrupted=True; afterSdkReturnInterrupted=True; productReceiptRollback=True; storeOwnersReopened=4; bothDurableFencesReleased=True; freshRootAudits=True; lateOriginalDeleteSdkAck=True; lateSdkReturnReceiptRecovered=True; laterTargetEditRetained=True; noWorkerRedispatch=True; historicalReplayDoesNotGrantReadiness=True; actualWorkerProcess=False; controlCliIntegrated=False.");
                if (retirementFault is not null) TestContext.WriteLine($"HostTransferSourceRetirementRecovery: fault={retirementFault}; sameInstance={sameInstance}; originalStartAndItemRetained=True; nativeDeleteCalls={nativeDeleteCalls}; remoteDeleteCalls={worker.Deletes}; nameAndBothFencesRetainedBeforeSettlement=True; firstReceiptImmutable=True; sameRoleStoreOwnerReopened=True; unfinishedRoleRotated=False; privateWholeBytesRetained=True; originalJournalAcknowledged=False.");
            }
            finally
            {
                NoteTransferStage("FixtureEnd");
                registry.Unregister(paths.SyncRootPath);
                RestoreSourceContextFixtureForCleanup(directory, paths.SyncRootPath, caller.User!);
                if (nestedSource)
                    RestoreTransferDirectoryForCleanup(new DirectoryInfo(Path.Combine(paths.SyncRootPath, "Docs", nestedSourceDirectory)), caller.User!);
                RestoreTransferArchiveForCleanup(paths.SyncRootPath, caller.User!);
                DeleteFixture(directory);
            }
        }
    }

    private static void AssertOriginalTransferSourceProjection(MirrorPulseNamespaceRetirement retirement,
        CloudItemState original, MirrorPulseLocalFileBinding localObject)
    {
        var projection = retirement.TransferSourceProjection; Assert.IsNotNull(projection);
        Assert.AreEqual(original.ItemId, projection.ItemId); Assert.AreEqual(original.RemoteId, projection.RemoteId);
        Assert.AreEqual(original.RelativePath, projection.RelativePath); Assert.AreEqual(original.RemoteRevision, projection.RemoteRevision);
        Assert.AreEqual(original.LocalFileId, projection.OfficialLocalFileId); Assert.AreEqual(localObject, projection.LocalObject);
        Assert.IsTrue(retirement.Intent.PreparedAt <= projection.CapturedAt && projection.CapturedAt <= retirement.StartedAt);
    }

    private static async Task ReconcileTransferFixtureJournalAsync(CloudFileSystem fileSystem, CloudLocalChangeFeed feed,
        MirrorPulseCfSharpStateSession state, MirrorPulseRootRouter router, MirrorPulseProductCatalog catalog,
        IMirrorPulseWorkerUploadTransport uploads, IMirrorPulseWorkerStatTransport stats, CancellationToken token)
    {
        // The transfer-only fixture deliberately has no ordinary upload pump. Defer both
        // roots through the normal durable rescan path so the transfer retains its originals.
        var policy = new MirrorPulseFullRescanPolicy(fileSystem, feed, state, router, catalog, uploads, stats, _ => false);
        CloudLocalChangeRescan? boundary = null;
        var recovery = new MirrorPulseFullRescanRecovery(catalog, stop =>
        {
            boundary = feed.BeginFullRescan();
            return policy.ReconcileAsync(stop);
        }, stop => feed.AcknowledgeFullRescanAsync(boundary!, stop), (_, _) => ValueTask.CompletedTask);
        while (true)
        {
            try
            {
                var result = await recovery.RunAsync(new(true), token);
                Assert.IsTrue(result.WasRequired);
                Assert.AreEqual(0, result.ReconciledEntryCount);
                break;
            }
            catch (InvalidOperationException error) when (error.Message is
                "A new loss signal must be persisted and reconciled before acknowledging the rescan." or
                "Metadata reconciliation changed after the rescan boundary. Repeat reconciliation from a new boundary.")
            {
                await Task.Delay(25, token);
            }
        }
        CollectionAssert.IsSubsetOf(router.Registrations.Select(root => root.RootId).ToArray(),
            (await catalog.ReadDeferredRescanRootsAsync(token)).ToArray());
    }

    private static async Task<T> PrepareTransferAfterReconciliationAsync<T>(Func<CancellationToken, ValueTask<T>> prepare,
        Func<CancellationToken, Task> reconcile, CancellationToken token)
    {
        while (true)
        {
            try { return await prepare(token); }
            catch (InvalidOperationException error) when (error.Message is
                "The original journal requires reconciliation before transfer capture." or
                "The original journal lost its captured reconciliation boundary.")
            {
                await reconcile(token);
            }
        }
    }

    private static async Task<IReadOnlyList<Guid>> WaitForTransferOriginalContentJournalAsync(CloudLocalChangeFeed feed,
        Guid sourceItemId, CancellationToken token, Func<CancellationToken, Task>? reconcile = null)
    {
        long? reconciliationSince = null;
        while (true)
        {
            var scan = await feed.BeginScanAsync(token);
            if (scan.RequiresFullRescan)
            {
                reconciliationSince ??= System.Diagnostics.Stopwatch.GetTimestamp();
                Assert.IsLessThan(TimeSpan.FromSeconds(5), System.Diagnostics.Stopwatch.GetElapsedTime(reconciliationSince.Value),
                    "The public transfer journal remained unavailable while reconciliation was required.");
                if (reconcile is not null) await reconcile(token);
                await Task.Delay(25, token);
                continue;
            }
            reconciliationSince = null;
            var ids = new List<Guid>(); long after = 0;
            bool lost = false;
            while (true)
            {
                var page = await feed.ReadAfterMetadataValidationAsync(scan, after, 64, token);
                if (page.RequiresFullRescan) { lost = true; break; }
                ids.AddRange(page.Changes.Where(change => change.ItemId == sourceItemId &&
                    change.Kind is CloudLocalChangeKind.Create or CloudLocalChangeKind.ContentUpdate).Select(change => change.OperationId));
                if (!page.HasMore) break;
                Assert.IsGreaterThan(after, page.LastScannedSequence); after = page.LastScannedSequence;
            }
            if (!lost && ids.Count != 0) return ids.AsReadOnly();
            await Task.Delay(10, token);
        }
    }

    private static async Task<IReadOnlyList<Guid>> ReadTransferOriginalJournalIdsAsync(CloudLocalChangeFeed feed, CancellationToken token)
    {
        var scan = await feed.BeginScanAsync(token); Assert.IsFalse(scan.RequiresFullRescan);
        var ids = new List<Guid>(); long after = 0;
        while (true)
        {
            var page = await feed.ReadAfterMetadataValidationAsync(scan, after, 64, token); Assert.IsFalse(page.RequiresFullRescan);
            ids.AddRange(page.Changes.Select(change => change.OperationId));
            if (!page.HasMore) return ids.AsReadOnly();
            Assert.IsGreaterThan(after, page.LastScannedSequence); after = page.LastScannedSequence;
        }
    }

    [TestMethod]
    public async Task TransferFixtureHydrationReadsTheAcceptedPublicIdentityThroughTheProductionDemandProvider()
    {
        var target = AdapterRootRegistrationMapper.Map(AdapterId.Parse("example.transfer-hydration"), InstanceId.New(),
            new("archive", "Archive", "Archive", false), RootRegistrationState.Active, identityScope: RootIdentityScope.InstanceRoot);
        var router = new MirrorPulseRootRouter(Path.Combine(Path.GetTempPath(), "MirrorPulse-tests", Guid.NewGuid().ToString("N")), [target]);
        using var caller = WindowsIdentity.GetCurrent(); await using var role = new MirrorPulseNamespaceExecutionSession();
        byte[] bytes = [5, 7, 11, 13];
        var identity = router.CreateFileIdentity(target.InstanceId, target.UniquenessKey, "target:original", "target-v1");
        var worker = new TransferNativeWorker(role, caller.User!, target, bytes, "original.bin") { HydrationIdentity = identity };
        var transport = new MirrorPulseNormalUserWorkerTransport(role, worker, worker, worker, worker, worker);
        var provider = new MirrorPulseDemandProvider(router, transport);
        await using var content = await provider.OpenReadAsync("Archive/moved.bin", identity.Encode(), bytes.LongLength, 0, bytes.LongLength);
        byte[] received = new byte[bytes.Length]; await content.ReadExactlyAsync(received);
        CollectionAssert.AreEqual(bytes, received); Assert.AreEqual(1, worker.RangeReads);
    }

    private static async Task PrepareTransferAcceptedSourceAsync(CloudFile file, MirrorPulseProductCatalog catalog,
        MirrorPulseRootRouter router, MirrorPulseNamespaceExecutionSession role, MirrorPulseNamespaceActor actor,
        RootRegistration root, byte[] bytes, CancellationToken token, Action<string>? report = null)
    {
        var confirmation = new MirrorPulseNamespaceContentConfirmation(catalog, router, actor, role);
        var before = await file.InspectAsync(token);
        var binding = await confirmation.CaptureUploadBindingAsync(file, before, token);
        var intent = new MirrorPulseMutationIntent(Guid.NewGuid(), root.InstanceId, root.UniquenessKey,
            MirrorPulseWorkerChangeKind.ContentUpdate, "original.bin", null, false, before.RemoteRevision,
            bytes.LongLength, Convert.ToHexString(SHA256.HashData(bytes)), MirrorPulseMutationOrigin.Journal, binding);
        await catalog.PrepareMutationAsync(intent, token);
        await catalog.TransitionMutationAsync(intent.OperationId, MirrorPulseMutationState.Prepared, MirrorPulseMutationState.Executing, cancellationToken: token);
        // Original source upload acceptance is a fixture premise. The public native confirmation,
        // retained identity, guarded source-delete producer and actual Worker call are exercised here.
        await catalog.TransitionMutationAsync(intent.OperationId, MirrorPulseMutationState.Executing, MirrorPulseMutationState.RemoteAccepted, "source-v1", token);
        var identity = router.CreateFileIdentity(root.InstanceId, root.UniquenessKey, "source:accepted-original", "source-v1");
        var proof = new MirrorPulseContentAcceptanceProof(intent.OperationId, binding, identity.ItemId, identity.RemoteId,
            "source-v1", bytes.LongLength, intent.ContentSha256!);
        await catalog.SaveContentAcceptanceProofAsync(proof, token);
        MirrorPulseContentConfirmationReceipt receipt = null!;
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            // A lost public protection reference discards the SDK's accumulated digest.
            // The fixture requires an accepted source. Replay ONLY the same durable
            // proof after checking the original object and complete bytes, within the same deadline.
            var current = await file.InspectAsync(token);
            Assert.AreEqual(binding.LocalObject, MirrorPulseContentConfirmation.CaptureUploadBinding(current).LocalObject);
            Assert.IsTrue(!current.IsPlaceholder || current.ContentAvailability == CloudContentAvailability.FullyAvailable);
            if (current.IsPlaceholder)
                Assert.IsTrue(Convert.ToBase64String(current.PlaceholderIdentity.Span) == binding.PreviousPlaceholderIdentity ||
                    current.PlaceholderIdentity.Span.SequenceEqual(identity.Encode()));
            byte[] actual = await File.ReadAllBytesAsync(file.FullPath, token);
            Assert.AreEqual(proof.Length, actual.LongLength);
            Assert.AreEqual(proof.Sha256, Convert.ToHexString(SHA256.HashData(actual)));
            receipt = await confirmation.ConfirmAsync(file, proof, token);
            report?.Invoke($"TransferSourceConfirmation: attempt={attempt}; outcome={receipt.Outcome}; stage={receipt.Stage}; nativeStage={receipt.NativeStage}; bytes={receipt.BytesVerified}; nativeApplied={receipt.NativeApplied}; nativeVerified={receipt.NativeConfirmationVerified}; projected={receipt.DurableProjectionCommitted}; preparationHResult={receipt.PreparationHResult?.ToString("X8", System.Globalization.CultureInfo.InvariantCulture) ?? "none"}; markHResult={receipt.NativeMarkHResult?.ToString("X8", System.Globalization.CultureInfo.InvariantCulture) ?? "none"}; nativeHResult={receipt.NativeErrorHResult?.ToString("X8", System.Globalization.CultureInfo.InvariantCulture) ?? "none"}; projectionHResult={receipt.ProjectionErrorHResult?.ToString("X8", System.Globalization.CultureInfo.InvariantCulture) ?? "none"}.");
            if (receipt.MayAcknowledge || receipt.Outcome is not (MirrorPulseContentConfirmationOutcome.Busy or MirrorPulseContentConfirmationOutcome.ProtectionLost)) break;
        }
        Assert.IsTrue(receipt.MayAcknowledge, $"Source confirmation requires its actual native/public acceptance: {receipt.Outcome}, stage={receipt.Stage}, nativeStage={receipt.NativeStage}, nativeHResult={receipt.NativeErrorHResult?.ToString("X8", System.Globalization.CultureInfo.InvariantCulture) ?? "none"}.");
        await catalog.TransitionMutationAsync(intent.OperationId, MirrorPulseMutationState.RemoteAccepted, MirrorPulseMutationState.Acknowledged, cancellationToken: token);
    }

    private static async Task ExecuteTransferPublicationFixtureSqlAsync(MirrorPulseStoragePaths paths, string sql, CancellationToken token)
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
        { DataSource = paths.ProductCatalogDatabasePath, Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
        await connection.OpenAsync(token); await using var command = connection.CreateCommand(); command.CommandText = sql;
        await command.ExecuteNonQueryAsync(token);
    }

    private static void RestoreTransferArchiveForCleanup(string syncRoot, SecurityIdentifier user) =>
        RestoreTransferDirectoryForCleanup(new DirectoryInfo(Path.Combine(syncRoot, "Archive")), user);

    private static void RestoreTransferDirectoryForCleanup(DirectoryInfo directory, SecurityIdentifier user)
    {
        // The preceding source-context helper validates the exact GUID, marker and sync-root path.
        if (!directory.Exists) return;
        if (directory.LinkTarget is not null) throw new InvalidOperationException("Transfer fixture cleanup cannot follow a directory link.");
        var access = new DirectorySecurity(); access.SetAccessRuleProtection(true, false);
        access.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        directory.SetAccessControl(access);
    }

    private sealed class TransferNativeWorker(MirrorPulseNamespaceExecutionSession role, SecurityIdentifier owner,
        RootRegistration target, byte[] bytes, string sourcePath) : IMirrorPulseWorkerUploadTransport, IMirrorPulseWorkerStatTransport,
        IMirrorPulseWorkerRangeTransport, IMirrorPulseWorkerDirectoryPageSource, IMirrorPulseWorkerMutationTransport
    {
        internal MirrorPulseNamespaceTransferPlan? Plan;
        internal int Uploads;
        internal int Deletes;
        internal int RangeReads;
        internal bool SourceDeleted;
        internal bool LocalOnlySourceListedRemotely;
        internal bool LoseDeleteReply;
        internal Action? DeleteInspection;
        internal CloudPlaceholderIdentity? HydrationIdentity;
        internal bool SupportsPreparedCopies;
        internal bool LoseCopyReply;
        internal int PreparedCopyPublications;
        internal SecurityIdentifier? ExpectedNamespaceRole;
        internal Func<CancellationToken, Task>? BeforeUpload;
        private bool IsSourceRoute(InstanceId instance, string? root) => Plan is { } plan &&
            instance == plan.SourceRoute.InstanceId && root == plan.SourceRoute.RootKey;
        private void AssertNormalUser()
        {
            using var identity = WindowsIdentity.GetCurrent();
            Assert.AreEqual(owner, identity.User); Assert.IsFalse(identity.Groups?.Contains(ExpectedNamespaceRole ?? role.RoleSid) ?? false);
        }
        private void RequireNormalUser(InstanceId instance, string? root, string path)
        {
            using var identity = WindowsIdentity.GetCurrent();
            Assert.AreEqual(owner, identity.User); Assert.IsFalse(identity.Groups?.Contains(ExpectedNamespaceRole ?? role.RoleSid) ?? false);
            Assert.AreEqual(target.InstanceId, instance); Assert.AreEqual(target.UniquenessKey, root); Assert.AreEqual("moved.bin", path);
        }
        public async ValueTask<string> UploadAsync(MirrorPulseWorkerUploadRequest request, CancellationToken token)
        {
            RequireNormalUser(request.InstanceId, request.RootKey, request.NormalizedPath); Uploads++;
            Assert.IsNotNull(Plan); Assert.AreEqual(Plan.CopyOperationId, request.OperationId);
            Assert.IsTrue(request.RequireConditionalTargetSupport && request.DestinationMustBeAbsent); Assert.IsNull(request.ExpectedRevision);
            if (BeforeUpload is not null) await BeforeUpload(token);
            using var content = new MemoryStream(); await request.Content.CopyToAsync(content, token);
            CollectionAssert.AreEqual(bytes, content.ToArray());
            if (SupportsPreparedCopies)
            {
                Assert.AreEqual(MirrorPulseDurableDirectoryCopyMode.Resume, request.DurableCopyMode);
                if (PreparedCopyPublications == 0) PreparedCopyPublications++;
                if (LoseCopyReply)
                {
                    LoseCopyReply = false;
                    throw new IOException("The original prepared copy reply was lost.");
                }
            }
            return "target-v1";
        }
        public bool SupportsDurableDirectoryCopy(InstanceId instanceId, string rootKey) =>
            SupportsPreparedCopies && instanceId == target.InstanceId && rootKey == target.UniquenessKey;
        public bool SupportsDurableDirectoryCopyPreparation(InstanceId instanceId, string rootKey) =>
            SupportsDurableDirectoryCopy(instanceId, rootKey);
        public ValueTask PrepareDirectoryCopyAsync(MirrorPulseWorkerPrepareDirectoryCopyRequest request, CancellationToken token)
        {
            RequireNormalUser(request.InstanceId, request.RootKey, request.NormalizedPath);
            Assert.AreEqual(Plan!.CopyOperationId, request.OperationId);
            return ValueTask.CompletedTask;
        }
        public ValueTask<string?> StatAsync(MirrorPulseWorkerStatRequest request, CancellationToken token)
        {
            if (IsSourceRoute(request.InstanceId, request.RootKey))
            {
                AssertNormalUser();
                int separator = sourcePath.IndexOf('/');
                Assert.AreEqual(separator < 0 ? sourcePath : sourcePath[..separator], request.NormalizedPath);
                return ValueTask.FromResult(SourceDeleted ? null : Plan!.SourceRemoteRevision);
            }
            RequireNormalUser(request.InstanceId, request.RootKey, request.NormalizedPath); return ValueTask.FromResult<string?>("target-v1");
        }
        public ValueTask<Stream> ReadRangeAsync(MirrorPulseWorkerReadRangeRequest request, CancellationToken token)
        {
            RequireNormalUser(request.InstanceId, request.RootKey, request.NormalizedPath);
            if (request.ExpectedRevision is { } revision) Assert.AreEqual("target-v1", revision);
            else
            {
                // Real hydration carries its accepted public identity. The explicit conditional
                // revision belongs to the separate whole-target verification transport request.
                Assert.IsNotNull(HydrationIdentity);
                var identity = CloudPlaceholderIdentity.Decode(request.FileIdentity.Span);
                Assert.AreEqual(HydrationIdentity.ItemId, identity.ItemId);
                Assert.AreEqual(HydrationIdentity.RemoteId, identity.RemoteId);
                Assert.AreEqual("target-v1", identity.RemoteRevision);
            }
            Interlocked.Increment(ref RangeReads);
            return ValueTask.FromResult<Stream>(new MemoryStream(bytes.AsSpan(checked((int)request.Offset), checked((int)request.Length)).ToArray(), writable: false));
        }
        public ValueTask<MirrorPulseWorkerDirectoryPage> ReadDirectoryPageAsync(MirrorPulseWorkerDirectoryPageRequest request, CancellationToken token)
        {
            if (IsSourceRoute(request.InstanceId, request.RootKey))
            {
                AssertNormalUser(); Assert.AreEqual(string.Empty, request.NormalizedPath);
                if (Plan!.SourceRemoteRevision is null && !LocalOnlySourceListedRemotely)
                    return ValueTask.FromResult(new MirrorPulseWorkerDirectoryPage([], ReadOnlyMemory<byte>.Empty, true));
                return ValueTask.FromResult(new MirrorPulseWorkerDirectoryPage([new("source:accepted-original", "source-v1", "File", sourcePath, bytes.LongLength, null, null, false)], ReadOnlyMemory<byte>.Empty, true));
            }
            RequireNormalUser(request.InstanceId, request.RootKey, "moved.bin"); Assert.AreEqual(string.Empty, request.NormalizedPath);
            return ValueTask.FromResult(new MirrorPulseWorkerDirectoryPage([new("target:original", "target-v1", "File", "moved.bin", bytes.LongLength, null, null, false)], ReadOnlyMemory<byte>.Empty, true));
        }
        public ValueTask<string?> DeleteAsync(MirrorPulseWorkerDeleteRequest request, CancellationToken token)
        {
            using var identity = WindowsIdentity.GetCurrent(); Assert.AreEqual(owner, identity.User);
            Assert.IsFalse(identity.Groups?.Contains(ExpectedNamespaceRole ?? role.RoleSid) ?? false);
            Assert.IsTrue(IsSourceRoute(request.InstanceId, request.RootKey));
            Assert.AreEqual(sourcePath, request.NormalizedPath);
            Assert.AreEqual(Plan!.DeleteOperationId, request.OperationId); Assert.AreEqual("source-v1", request.ExpectedRevision); Assert.IsFalse(request.IsDirectory);
            Deletes++; DeleteInspection?.Invoke(); SourceDeleted = true;
            if (LoseDeleteReply) throw new IOException("Synthetic response loss after the original conditional source delete.");
            return ValueTask.FromResult<string?>(null);
        }
        public ValueTask<string> MoveAsync(MirrorPulseWorkerMoveRequest request, CancellationToken token) =>
            throw new AssertFailedException("A transfer is not a same-root Worker move.");
    }
}
