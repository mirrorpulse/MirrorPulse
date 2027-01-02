using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using CfSharp;
using Microsoft.Data.Sqlite;
using MirrorPulse.Core.CloudFiles;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.Security;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;
using MirrorPulse.Core.Tests;

namespace MirrorPulse.CloudFiles.CfSharp.Tests;

public sealed partial class MirrorPulseWindowsNamespacePermissionLeaseTests
{
    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles"), TestCategory("SignedDirectoryTransfer")]
    public Task NativeSignedLocalDirectoryTransferResumesAcrossTwoSingleRootInstances() => VerifySignedDirectoryTransferAsync(null);

    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles"), TestCategory("SignedDirectoryTransfer")]
    public Task NativeSignedLocalDirectoryTransferResumesAfterNativeDeleteAcrossHostRoles() =>
        VerifySignedDirectoryTransferAsync(null, MirrorPulseTransferSourceRetirementCheckpoint.AfterNativeDeletion);

    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles"), TestCategory("SignedDirectoryTransfer")]
    public Task NativeSignedLocalDirectoryTransferResumesBeforeNativeDeleteAcrossHostRoles() =>
        VerifySignedDirectoryTransferAsync(null, MirrorPulseTransferSourceRetirementCheckpoint.BeforeNativeDeletion);

    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles"), TestCategory("SignedDirectoryTransfer")]
    public Task NativeSignedLocalDirectoryTransferResumesAfterWorkerDeleteAcrossHostRoles() =>
        VerifySignedDirectoryTransferAsync(null, MirrorPulseTransferSourceRetirementCheckpoint.BeforeFirstDirectoryNativeRetirement);

    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles"), TestCategory("SignedDirectoryTransfer")]
    public Task NativeSignedLocalDirectoryTransferResumesBeforeWorkerReceiptAcrossHostRoles() =>
        VerifySignedDirectoryTransferAsync(null, MirrorPulseTransferSourceRetirementCheckpoint.AfterDirectoryWorkerDeletionBeforeReceipt);

    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles"), TestCategory("SignedDirectoryTransfer")]
    public Task NativeSignedLocalDirectoryTransferResumesBeforeWorkerDispatchAcrossHostRoles() =>
        VerifySignedDirectoryTransferAsync(null, MirrorPulseTransferSourceRetirementCheckpoint.BeforeDirectoryWorkerDeletion);

    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles"), TestCategory("SignedDirectoryTransfer")]
    public Task NativeSignedLocalDirectoryTransferResumesBeforeWorkerStartAcrossHostRoles() =>
        VerifySignedDirectoryTransferAsync(null, MirrorPulseTransferSourceRetirementCheckpoint.BeforeDirectoryWorkerDeletionStart);

    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles"), TestCategory("SignedDirectoryTransfer")]
    public Task NativeSignedLocalDirectoryTransferResumesPartialTargetPublicationAcrossHostRoles() =>
        VerifySignedDirectoryTransferAsync(null, publicationCut: MirrorPulseTransferPublicationCheckpoint.AfterRegistration);

    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles"), TestCategory("SignedDirectoryTransfer")]
    public Task NativeSignedLocalDirectoryTransferRecoversObservedTargetBeforeRegistrationAcrossHostRoles() =>
        VerifySignedDirectoryTransferAsync(null, publicationCut: MirrorPulseTransferPublicationCheckpoint.AfterObservation);

    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles"), TestCategory("SignedDirectoryTransfer")]
    [DataRow(0)]
    [DataRow(1)]
    public Task NativeSignedLocalDirectoryTransferResumesSelectedTargetBeforeFirstNativeStartAcrossHostRoles(int selectedOrdinal) =>
        VerifySignedDirectoryTransferAsync(null, publicationCut: MirrorPulseTransferPublicationCheckpoint.BeforeStart,
            selectedTargetOrdinal: selectedOrdinal);

    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles"), TestCategory("SignedDirectoryTransfer")]
    [DataRow(0)]
    [DataRow(2)]
    public Task NativeSignedLocalDirectoryTransferContinuesOriginalStartBeforeSdkPreparation(int selectedOrdinal) =>
        VerifySignedDirectoryTransferAsync(null, publicationCut: MirrorPulseTransferPublicationCheckpoint.AfterStart,
            selectedTargetOrdinal: selectedOrdinal);

    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles"), TestCategory("SignedDirectoryTransfer")]
    [DataRow(0)]
    [DataRow(2)]
    public Task NativeSignedLocalDirectoryTransferRecoversStartedTargetBeforeSdkPreparationAcrossHostRoles(int selectedOrdinal) =>
        VerifySignedDirectoryTransferAsync(null, publicationCut: MirrorPulseTransferPublicationCheckpoint.AfterStart,
            selectedTargetOrdinal: selectedOrdinal, restartStartedTarget: true);

    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles"), TestCategory("SignedDirectoryTransfer")]
    [DataRow(0)]
    [DataRow(2)]
    public Task NativeSignedLocalDirectoryTransferRecoversOriginalCreationBeforeFirstObservationAcrossHostRoles(int selectedOrdinal) =>
        VerifySignedDirectoryTransferAsync(null, publicationCut: MirrorPulseTransferPublicationCheckpoint.AfterCreation,
            selectedTargetOrdinal: selectedOrdinal);

    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles"), TestCategory("SignedDirectoryTransfer")]
    public Task NativeSignedLocalDirectoryTransferPublishesSuccessorsAtReusedBackendIds() =>
        VerifySignedDirectoryTransferAsync(null, verifySameBackendSuccessor: true);

    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles"), TestCategory("SignedDirectoryTransferEarlyCopy")]
    public Task NativeSignedLocalDirectoryTransferStartsOriginalCopyAfterHostRoleChange() =>
        VerifySignedDirectoryTransferAsync(null, restartBeforeCopy: true);

    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles"), TestCategory("SignedDirectoryTransferEarlyCopy")]
    public Task NativeSignedLocalDirectoryTransferResumesAfterAcceptedCopyAcrossHostRoles() =>
        VerifySignedDirectoryTransferAsync(null, copyCut: MirrorPulseDirectoryTransferCopyCheckpoint.AfterAcceptance);

    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles"), TestCategory("SignedDirectoryTransferEarlyCopy")]
    public Task NativeSignedLocalDirectoryTransferRetainsFencesForUnreceiptedCopyAcrossHostRoles() =>
        VerifySignedDirectoryTransferAsync(null, copyCut: MirrorPulseDirectoryTransferCopyCheckpoint.BeforeAcceptance);

    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles"), TestCategory("SignedDirectoryTransfer")]
    public Task NativeSignedLocalDirectoryTransferResumesAfterCopyPreparationAcrossHostRoles() =>
        VerifySignedDirectoryTransferAsync(null, copyCut: MirrorPulseDirectoryTransferCopyCheckpoint.AfterPreparation, preparedCopy: true);

    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles"), TestCategory("SignedDirectoryTransfer")]
    public Task NativeSignedLocalDirectoryTransferResumesBeforeCopyDispatchAcrossHostRoles() =>
        VerifySignedDirectoryTransferAsync(null, copyCut: MirrorPulseDirectoryTransferCopyCheckpoint.BeforeDispatch, preparedCopy: true);

    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles"), TestCategory("SignedDirectoryTransfer")]
    public Task NativeSignedLocalDirectoryTransferReplaysDurableCopyAcrossHostRoles() =>
        VerifySignedDirectoryTransferAsync(null, copyCut: MirrorPulseDirectoryTransferCopyCheckpoint.BeforeAcceptance, preparedCopy: true);

    [TestMethod, DoNotParallelize, TestCategory("NativeCloudFiles"), TestCategory("SignedDirectoryTransfer")]
    public Task NativeSignedLocalDirectoryTransferToWebDavRejectsUnsupportedReverseBeforeMutation()
    {
        string? webDavPackage = Environment.GetEnvironmentVariable("MP_SIGNED_WEBDAV_PACKAGE");
        if (string.IsNullOrWhiteSpace(webDavPackage)) Assert.Inconclusive("Requires the frozen signed WebDAV package.");
        return VerifySignedDirectoryTransferAsync(webDavPackage);
    }

    private async Task VerifySignedDirectoryTransferAsync(string? webDavPackage,
        MirrorPulseTransferSourceRetirementCheckpoint? restartCut = null, MirrorPulseTransferPublicationCheckpoint? publicationCut = null,
        bool verifySameBackendSuccessor = false, bool restartBeforeCopy = false,
        MirrorPulseDirectoryTransferCopyCheckpoint? copyCut = null, bool preparedCopy = false, int selectedTargetOrdinal = 0,
        bool restartStartedTarget = false)
    {
        bool interruptDuringPublication = publicationCut is not null;
        bool interruptBeforeTargetStart = publicationCut == MirrorPulseTransferPublicationCheckpoint.BeforeStart;
        bool interruptBeforeSdkPreparation = publicationCut == MirrorPulseTransferPublicationCheckpoint.AfterStart;
        bool interruptBeforeObservation = publicationCut == MirrorPulseTransferPublicationCheckpoint.AfterCreation;
        bool interruptBeforeRegistration = publicationCut == MirrorPulseTransferPublicationCheckpoint.AfterObservation;
        bool restartDuringCopy = restartBeforeCopy || copyCut is not null;
        bool unreceiptedCopy = copyCut == MirrorPulseDirectoryTransferCopyCheckpoint.BeforeAcceptance && !preparedCopy;
        bool firstCopyStarted = copyCut is not null and not MirrorPulseDirectoryTransferCopyCheckpoint.AfterPreparation;
        bool firstCopyPublished = copyCut is MirrorPulseDirectoryTransferCopyCheckpoint.BeforeAcceptance or MirrorPulseDirectoryTransferCopyCheckpoint.AfterAcceptance;
        bool restartDuringTransfer = restartCut is not null || interruptDuringPublication || restartDuringCopy;
        bool interruptBeforeNativeDelete = restartCut == MirrorPulseTransferSourceRetirementCheckpoint.BeforeNativeDeletion;
        bool interruptAfterWorkerDelete = restartCut == MirrorPulseTransferSourceRetirementCheckpoint.BeforeFirstDirectoryNativeRetirement;
        bool interruptBeforeWorkerReceipt = restartCut == MirrorPulseTransferSourceRetirementCheckpoint.AfterDirectoryWorkerDeletionBeforeReceipt;
        bool interruptBeforeWorkerDispatch = restartCut == MirrorPulseTransferSourceRetirementCheckpoint.BeforeDirectoryWorkerDeletion;
        bool interruptBeforeWorkerStart = restartCut == MirrorPulseTransferSourceRetirementCheckpoint.BeforeDirectoryWorkerDeletionStart;
        bool sourceStillRemote = interruptBeforeWorkerDispatch || interruptBeforeWorkerStart || interruptDuringPublication || restartDuringCopy;
        bool noWorkerReceiptBeforeRestart = sourceStillRemote || interruptBeforeWorkerReceipt;
        bool noNativeStartsBeforeRestart = interruptAfterWorkerDelete || noWorkerReceiptBeforeRestart;
        string? package = Environment.GetEnvironmentVariable("MP_SIGNED_LOCAL_PACKAGE");
        if (Environment.GetEnvironmentVariable("MIRRORPULSE_NATIVE_TEST") != "1" || string.IsNullOrWhiteSpace(package))
            Assert.Inconclusive("Requires the disposable native Windows environment and the frozen signed Local package.");
        MirrorPulseNamespaceExecutionSessionTests.AssertExpectedArchitecture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        CancellationToken token = deadline.Token;
        using var caller = WindowsIdentity.GetCurrent();
        var owner = caller.User ?? throw new InvalidOperationException("The native fixture has no Windows owner.");
        string directory = Path.Combine(Path.GetTempPath(), "MirrorPulse-native-tests", Guid.NewGuid().ToString("N"));
        var paths = new MirrorPulseStoragePaths(Path.Combine(directory, "sync"), Path.Combine(directory, "data"));
        string sourceBackend = Path.Combine(directory, "source");
        string targetBackend = Path.Combine(directory, "target");
        const string original = "tree/deep/payload.bin";
        const string transferred = "copied/deep/payload.bin";
        byte[] bytes = [17, 31, 43, 59, 71, 83];
        await using var webDav = webDavPackage is null ? null : new SignedWebDavV2HttpFixture("directory-transfer", null);
        webDav?.Files.Clear();
        Directory.CreateDirectory(Path.Combine(sourceBackend, "tree", "deep"));
        Directory.CreateDirectory(targetBackend);
        await File.WriteAllBytesAsync(Path.Combine(sourceBackend, original), bytes, token);
        var registry = new CfSharpMirrorPulseCloudRootRegistry();
        bool registered = false;
        bool succeeded = false;
        var retainedSuccessors = new List<MirrorPulseRemoteIdentityGeneration>();
        try
        {
            registry.Register(new(paths.SyncRootPath, "0.1.0", Guid.NewGuid(), [1, 2, 3]));
            registered = true;
            await File.WriteAllTextAsync(Path.Combine(directory, ".mp-permission-fixture"), string.Empty, token);
            await ExerciseAsync();
            if (verifySameBackendSuccessor)
            {
                Assert.HasCount(3, retainedSuccessors);
                await using var reopened = await MirrorPulseProductCatalog.OpenAsync(paths, token);
                foreach (var selected in retainedSuccessors)
                    Assert.AreEqual(selected, await reopened.ReadRemoteIdentityGenerationAsync(selected.RootId, selected.BaseItemId, token));
                string digest = await ReadSignedPackageDigestAsync();
                TestContext.WriteLine($"SignedDirectoryTransfer: packageSha256={digest}; reusedBackendIds=3; generationsRetained=3; oldCallbacksRejected=True; replacementSourceBytesVerified=True; originalTargetBytesVerified=True; completedTransferReplayPreservedSuccessors=True.");
            }
            succeeded = true;
        }
        finally
        {
            try
            {
                if (registered) await RemoveKnownRegisteredFixturePlaceholdersForCleanupAsync(directory, paths, owner,
                    ["Docs", "Docs/tree", "Docs/tree/deep", "Archive", "Archive/copied", "Archive/copied/deep"],
                    ["Docs/" + original, "Archive/" + transferred]);
            }
            catch (Exception error) when (!succeeded && error is IOException or UnauthorizedAccessException)
            {
                TestContext.WriteLine("The disposed fixture also reported a cleanup failure.");
            }
            finally { if (registered) registry.Unregister(paths.SyncRootPath); }
            try { DeleteFixture(directory); }
            catch (Exception error) when (!succeeded && error is IOException or UnauthorizedAccessException)
            {
                TestContext.WriteLine("The disposed fixture also reported a final cleanup failure.");
            }
        }

        async Task ExerciseAsync()
        {
            await using var catalog = await MirrorPulseProductCatalog.OpenAsync(paths, token);
            string rid = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64";
            var installed = await catalog.InstallSignedAdapterAsync(package, package + ".signature.json",
                Path.Combine(paths.DataRootPath, "installed"), rid, cancellationToken: token);
            Assert.IsTrue(installed.IsSigned);
            Assert.AreEqual("com.mirrorpulse.adapter.local", installed.AdapterId.Value);
            var targetInstallation = installed;
            if (webDavPackage is not null)
            {
                targetInstallation = await catalog.InstallSignedAdapterAsync(webDavPackage, webDavPackage + ".signature.json",
                    Path.Combine(paths.DataRootPath, "installed"), rid, cancellationToken: token);
                Assert.IsTrue(targetInstallation.IsSigned);
                Assert.AreEqual("com.mirrorpulse.adapter.webdav", targetInstallation.AdapterId.Value);
            }
            string files = Path.Combine(paths.DataRootPath, "files");
            await catalog.CreateInstanceAsync(installed.InstallId, "Docs",
                new Dictionary<string, string> { ["sourceDirectory"] = sourceBackend }, [], files,
                Path.Combine(paths.DataRootPath, "transfer-cache"),
                rootLabels: new Dictionary<string, string> { [installed.Manifest.RootDefinitions.Single().Key] = "Docs" }, cancellationToken: token);
            var targetConfiguration = webDav is null
                ? new Dictionary<string, string> { ["sourceDirectory"] = targetBackend }
                : new Dictionary<string, string> { ["endpoint"] = webDav.Endpoint.AbsoluteUri };
            await catalog.CreateInstanceAsync(targetInstallation.InstallId, "Archive", targetConfiguration, [], files,
                Path.Combine(paths.DataRootPath, "transfer-cache"),
                rootLabels: new Dictionary<string, string> { [targetInstallation.Manifest.RootDefinitions.Single().Key] = "Archive" },
                cancellationToken: token);
            var topology = await catalog.ReadAdapterTopologyAsync(token);
            var sourceRoot = topology.Roots.Single(root => root.Label == "Docs");
            var targetRoot = topology.Roots.Single(root => root.Label == "Archive");
            Assert.AreNotEqual(sourceRoot.InstanceId, targetRoot.InstanceId);
            var identityResolver = verifySameBackendSuccessor ? new MirrorPulseRemoteIdentityResolver(catalog) : null;
            var router = new MirrorPulseRootRouter(paths.SyncRootPath, topology.Roots, identityResolver: identityResolver);
            string workerDiagnostics = Path.Combine(directory, "worker-diagnostics");
            await using var worker = new AdapterInstanceProcessSupervisor(catalog, new WindowsCredentialManagerStore(),
                diagnosticsDirectory: workerDiagnostics);
            try
            {
                await worker.StartAsync(topology);
                while (!worker.IsConnected(sourceRoot.InstanceId) || !worker.IsConnected(targetRoot.InstanceId))
                    await Task.Delay(25, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                TestContext.WriteLine($"SignedDirectoryTransferWorkerStartup: sourceConnected={worker.IsConnected(sourceRoot.InstanceId)}; targetConnected={worker.IsConnected(targetRoot.InstanceId)}.");
                try
                {
                    TestContext.WriteLine(await WorkerFailureTestDiagnostics.ReadAsync(workerDiagnostics));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
                {
                    TestContext.WriteLine($"Could not read the original Worker startup diagnostics ({error.GetType().Name}).");
                }
                throw;
            }
            Assert.IsTrue(worker.SupportsAtomicDirectoryDeletion(sourceRoot.InstanceId));
            Assert.AreEqual(2, worker.GetConnectedProtocolVersion(targetRoot.InstanceId));
            bool durableCopyNegotiated = worker.SupportsDurableDirectoryCopy(targetRoot.InstanceId, targetRoot.UniquenessKey);
            bool preparedCopyNegotiated = worker.SupportsDurableDirectoryCopyPreparation(targetRoot.InstanceId, targetRoot.UniquenessKey);
            if (preparedCopy)
                Assert.IsTrue(durableCopyNegotiated && preparedCopyNegotiated,
                    "The signed target Worker must negotiate preparation for its actual root.");

            await using var execution = new MirrorPulseNamespaceExecutionSession();
            await using var actor = new MirrorPulseNamespaceActor();
            await using var scheduler = new MirrorPulseInstanceScheduler();
            await using var work = new MirrorPulseNamespaceWorkAdmission([sourceRoot.RootId, targetRoot.RootId]);
            var transport = new MirrorPulseNormalUserWorkerTransport(execution, worker, worker, worker, worker, worker);
            var provider = new MirrorPulseDemandProvider(router, transport, new MirrorPulseAdapterDirectoryPageSource(transport), work, catalog);
            const string interruption = "Fixture interruption at the selected directory transfer checkpoint.";
            var transfers = new MirrorPulseTransferWorkerServices(transport, transport, transport, transport,
                worker.GetConnectedProtocolVersion, transport)
            {
                DirectoryCopyCheckpoint = (checkpoint, ordinal, _) =>
                {
                    if (checkpoint == copyCut && ordinal == 0) throw new IOException(interruption);
                    return ValueTask.CompletedTask;
                }
            };
            bool interrupt = !interruptBeforeSdkPreparation;
            int targetPublicationStarts = 0;
            bool interruptAcknowledgement = webDav is null && !restartDuringTransfer;
            CloudLocalChangeFeed? journal = null;
            CloudFileSystem? journalOwner = null;
            MirrorPulseCfSharpStateSession? initialState = null;
            var callerCreationReceipts = new Dictionary<Guid, CloudPlaceholderCreationReceipt>();
            var interruptedCheckpoint = restartCut ?? MirrorPulseTransferSourceRetirementCheckpoint.AfterNativeDeletion;
            const string acknowledgementInterruption = "Fixture interruption after the original SDK acknowledgement.";
            var factory = new CfSharpMirrorPulseCloudRuntimeFactory(provider, null, transport, transport, router, catalog,
                worker.IsConnected, scheduler: scheduler, namespaceExecution: execution, namespaceActor: actor, namespaceWork: work,
                initializeNamespaceOnStart: true, transfers: transfers)
            {
                TransferJournalReady = feed => journal = feed,
                TransferJournalOwnerReady = (owner, state) => { journalOwner = owner; initialState = state; },
                TransferCreationReceiptReady = receipt => callerCreationReceipts.Add(receipt.OperationId, receipt),
                TransferPublicationCheckpoint = (checkpoint, _) =>
                {
                    if (checkpoint == publicationCut &&
                        (!(interruptBeforeTargetStart || interruptBeforeSdkPreparation || interruptBeforeObservation) ||
                            targetPublicationStarts++ == selectedTargetOrdinal))
                        throw new IOException(interruption);
                    return ValueTask.CompletedTask;
                },
                TransferSourceRetirementCheckpoint = (checkpoint, _) =>
                {
                    if (interrupt && checkpoint == interruptedCheckpoint)
                    {
                        interrupt = false;
                        throw new IOException(interruption);
                    }
                    return ValueTask.CompletedTask;
                },
                TransferAcknowledgementCheckpoint = (checkpoint, _) =>
                {
                    if (interruptAcknowledgement && checkpoint == MirrorPulseTransferAcknowledgementCheckpoint.AfterSdkAcknowledgement)
                    {
                        interruptAcknowledgement = false;
                        throw new IOException(acknowledgementInterruption);
                    }
                    return ValueTask.CompletedTask;
                }
            };
            await using var runtime = factory.Create(paths);
            await runtime.StartAsync(token);
            Assert.HasCount(2, runtime.NamespaceStartupResults);
            Assert.IsTrue(runtime.NamespaceStartupResults.All(root => root.Admitted && root.RecoveryCode is null));
            var rootIdentity = router.CreateRootPage().Children.Single(child => child.Name == "Docs").Identity;
            await provider.FetchChildrenAsync("Docs", rootIdentity.Encode(), null, token);
            foreach (string path in new[] { "tree", "tree/deep" })
            {
                string? revision = await worker.StatAsync(new(sourceRoot.InstanceId, path, sourceRoot.UniquenessKey), token);
                Assert.IsNotNull(revision);
                var identity = router.CreateFileIdentity(sourceRoot.InstanceId, sourceRoot.UniquenessKey, path, revision);
                await provider.FetchChildrenAsync("Docs/" + path, identity.Encode(), null, token);
            }
            var source = await runtime.InspectNamespaceMemberAsync("Docs/tree", true, token);
            var target = await runtime.InspectNamespaceMemberAsync("Archive", true, token);
            IReadOnlyList<Guid> originalNotifications = [];
            if (webDav is null)
            {
                // Keep a real original content notification pending on a remote-backed file.
                // The command, not an independent upload pump, owns its settlement in this fixture.
                string localFile = Path.Combine(paths.SyncRootPath, "Docs", original);
                CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(localFile, token));
                // This fixture has no upload pump. Finish the initial read before creating
                // the deliberate pending write. Never acknowledge or discard prior observations.
                var hydrated = await journalOwner!.GetFile("Docs/" + original).InspectAsync(token);
                Assert.AreEqual(CloudContentAvailability.FullyAvailable, hydrated.ContentAvailability);
                Assert.IsNotNull(hydrated.LocalBinding);
                var initialJournal = await WaitForStableRecursiveJournalAsync(initialState!.OpenStore, token);
                TestContext.WriteLine($"Before write: {string.Join(", ", initialJournal.Values.Select(r => $"{r.Sequence}:{r.Kind}:{r.ItemId.HasValue}"))}");
                if (interruptBeforeNativeDelete || interruptAfterWorkerDelete)
                {
                    // These retirement cuts qualify the ordinary-file projection and its later conversion.
                    await File.WriteAllBytesAsync(localFile, bytes, token);
                }
                else
                {
                    await using var writer = new FileStream(localFile, FileMode.Open, FileAccess.Write, FileShare.Read);
                    await writer.WriteAsync(bytes, token);
                    writer.Flush(flushToDisk: true);
                }
                var leaf = await runtime.InspectNamespaceMemberAsync("Docs/" + original, false, token);
                var originalIdentity = await catalog.ReadNamespaceMemberIdentityAsync(leaf.MemberId, token);
                Assert.IsNotNull(originalIdentity.ItemId);
                Assert.IsNotNull(journal);
                originalNotifications = await WaitForTransferOriginalContentJournalAsync(journal, originalIdentity.ItemId.Value, token,
                    ReconcileInitialJournalAsync);
            }
            var observations = await ReadRecursiveJournalOriginalsAsync(initialState!.OpenStore, token);
            TestContext.WriteLine($"Before transfer: {string.Join(", ", observations.Values.Select(r => $"{r.Sequence}:{r.Kind}:{r.ItemId.HasValue}"))}");
            Guid operationId = Guid.NewGuid();
            Assert.IsTrue(await PrepareTransferAfterReconciliationAsync(
                stop => runtime.PrepareDirectoryNamespaceTransferAsync(operationId, source.MemberId, target.MemberId, "copied", stop),
                ReconcileInitialJournalAsync, token));
            Task ReconcileInitialJournalAsync(CancellationToken stop) =>
                ReconcileTransferFixtureJournalAsync(journalOwner!, journal!, initialState!, router, catalog, transport, transport, stop);
            var plan = await catalog.ReadNamespaceDirectoryTransferAsync(operationId, token);
            Assert.IsNotNull(plan);
            Assert.IsTrue(originalNotifications.All(id => plan.Originals.Members.Any(change => change.OperationId == id)));
            foreach (var row in observations.Values.Where(r => r.ItemId is null && r.Kind == "ContentUpdate"))
            {
                var retained = plan.Originals.Members.Single(r => r.OperationId == row.OperationId);
                Assert.IsNull(retained.ItemId);
                Assert.AreEqual(row.Sequence, retained.Sequence);
            }
            var pending = (await catalog.ReadPendingNamespaceTransferStatusesAsync(sourceRoot.RootId, token)).Single();
            Assert.AreEqual(pending, (await catalog.ReadPendingNamespaceTransferStatusesAsync(targetRoot.RootId, token)).Single());
            Assert.IsTrue(pending.IsDirectory && pending.RootsFenced);

            if (!restartBeforeCopy)
            {
                var stopped = await Assert.ThrowsExactlyAsync<IOException>(async () => await runtime.ResumeDirectoryNamespaceTransferAsync(operationId, token));
                Assert.AreEqual(interruption, stopped.Message);
            }
            var deletion = await catalog.ReadNamespaceDirectoryTransferSourceDeletionAsync(operationId, token);
            var originalTargets = new List<MirrorPulseDirectoryTransferTargetBirth>();
            MirrorPulseNamespaceBirthObservation? originalTargetObservation = null;
            MirrorPulseNamespaceBirthStart? originalCreationStart = null;
            MirrorPulseDirectoryTransferCopy? originalCopy = null;
            string? originalCopiedRevision = null;
            if (restartDuringCopy)
            {
                originalCopy = await catalog.ReadNamespaceDirectoryTransferCopyAsync(operationId, token);
                Assert.HasCount(3, originalCopy.Steps);
                Assert.IsTrue(originalCopy.Steps.Skip(1).All(step => step.StartedAt is null && step.AcceptedAt is null));
                Assert.AreEqual(firstCopyStarted, originalCopy.Steps[0].StartedAt is not null);
                Assert.AreEqual(copyCut == MirrorPulseDirectoryTransferCopyCheckpoint.AfterAcceptance, originalCopy.Steps[0].AcceptedAt is not null);
                Assert.AreEqual(firstCopyPublished, Directory.Exists(Path.Combine(targetBackend, "copied")));
                Assert.IsFalse(Directory.Exists(Path.Combine(targetBackend, "copied", "deep")));
                Assert.IsNull(deletion);
                Assert.IsNull(await catalog.ReadNamespaceDirectoryTransferTargetAsync(operationId, token));
                Assert.AreEqual(firstCopyStarted && durableCopyNegotiated, originalCopy.Steps[0].Durable);
                if (preparedCopy || preparedCopyNegotiated && copyCut is not null)
                {
                    Assert.IsTrue(originalCopy.Steps[0].PreparationSelected);
                }
                if (durableCopyNegotiated && firstCopyPublished)
                {
                    originalCopiedRevision = await worker.StatAsync(new(targetRoot.InstanceId, "copied", targetRoot.UniquenessKey), token);
                    Assert.IsNotNull(originalCopiedRevision);
                }
            }
            else if (interruptBeforeWorkerStart || interruptDuringPublication)
            {
                Assert.IsNull(deletion);
                int expectedBirths = interruptBeforeTargetStart || interruptBeforeSdkPreparation || interruptBeforeObservation ? selectedTargetOrdinal + 1 :
                    interruptDuringPublication ? 1 : plan.Members.Count;
                for (int ordinal = 0; ordinal < expectedBirths; ordinal++)
                {
                    var birth = await catalog.ReadNamespaceDirectoryTransferBirthAsync(operationId, ordinal, token);
                    Assert.IsNotNull(birth);
                    if (interruptBeforeTargetStart && ordinal == selectedTargetOrdinal)
                    {
                        Assert.IsNull(await catalog.ReadNamespaceBirthStartAsync(birth.Birth.OperationId, token));
                        Assert.IsNull(await catalog.ReadNamespaceBirthObservationAsync(birth.Birth.OperationId, token));
                        Assert.IsNull(await catalog.ReadNamespaceMemberAsync(birth.Birth.OperationId, token));
                        Assert.IsFalse(Directory.Exists(Path.Combine(paths.SyncRootPath, plan.Members[ordinal].TargetRelativePath)));
                        Assert.IsNull((await catalog.ReadNamespaceTransferStatusAsync(operationId, token))!.PendingTargetBinding);
                    }
                    else if (interruptBeforeSdkPreparation && ordinal == selectedTargetOrdinal)
                    {
                        originalCreationStart = await catalog.ReadNamespaceBirthStartAsync(birth.Birth.OperationId, token);
                        Assert.IsNotNull(originalCreationStart);
                        Assert.AreEqual(2, originalCreationStart.Version);
                        Assert.IsNull(await catalog.ReadNamespaceBirthObservationAsync(birth.Birth.OperationId, token));
                        Assert.IsNull(await catalog.ReadNamespaceMemberAsync(birth.Birth.OperationId, token));
                        Assert.IsFalse(callerCreationReceipts.ContainsKey(birth.Birth.OperationId));
                        string nativePath = Path.Combine(paths.SyncRootPath, birth.Birth.RelativePath);
                        Assert.IsFalse(File.Exists(nativePath) || Directory.Exists(nativePath));
                        Assert.AreEqual(new MirrorPulseTransferPendingTargetBinding(originalCreationStart.OperationId, originalCreationStart.StartedAt),
                            (await catalog.ReadNamespaceTransferStatusAsync(operationId, token))!.PendingTargetBinding);
                    }
                    else if (interruptBeforeObservation && ordinal == selectedTargetOrdinal)
                    {
                        var start = await catalog.ReadNamespaceBirthStartAsync(birth.Birth.OperationId, token);
                        Assert.IsNotNull(start);
                        Assert.AreEqual(2, start.Version);
                        originalCreationStart = start;
                        Assert.IsNull(await catalog.ReadNamespaceBirthObservationAsync(birth.Birth.OperationId, token));
                        Assert.IsNull(await catalog.ReadNamespaceMemberAsync(birth.Birth.OperationId, token));
                        string nativePath = Path.Combine(paths.SyncRootPath, birth.Birth.RelativePath);
                        Assert.IsTrue(birth.Birth.IsDirectory ? Directory.Exists(nativePath) : File.Exists(nativePath));
                        Assert.IsTrue(callerCreationReceipts.ContainsKey(birth.Birth.OperationId));
                        var pendingBinding = (await catalog.ReadNamespaceTransferStatusAsync(operationId, token))!.PendingTargetBinding;
                        Assert.AreEqual(new MirrorPulseTransferPendingTargetBinding(start.OperationId, start.StartedAt), pendingBinding);
                        await using var sdk = await initialState!.OpenStore.BeginTransactionAsync(token);
                        var persisted = await sdk.Items.GetByItemIdAsync(birth.Plan.ItemId, token);
                        Assert.IsNotNull(persisted);
                        Assert.AreEqual(birth.Plan.RemoteId, persisted.RemoteId);
                        Assert.AreEqual(birth.Plan.RemoteRevision, persisted.RemoteRevision);
                        Assert.IsTrue(persisted.UpdatedAt >= start.StartedAt);
                        Assert.IsNull(persisted.LocalFileId, "The recoverable creation receipt retains the full original binding independently of the legacy item row.");
                        await sdk.RollbackAsync(token);
                    }
                    else if (interruptBeforeRegistration)
                    {
                        var observed = await catalog.ReadNamespaceBirthObservationAsync(birth.Birth.OperationId, token);
                        Assert.IsNotNull(observed);
                        Assert.AreEqual(birth.Plan.ItemId, observed.ItemId);
                        Assert.AreEqual(birth.Plan.RemoteId, observed.RemoteId);
                        Assert.IsNull(await catalog.ReadNamespaceMemberAsync(birth.Birth.OperationId, token));
                        originalTargetObservation = observed;
                    }
                    else Assert.IsNotNull(await catalog.ReadNamespaceMemberProtectionSnapshotAsync(birth.Birth.OperationId, token));
                    originalTargets.Add(birth);
                }
                if (interruptDuringPublication)
                    Assert.IsNull(await catalog.ReadNamespaceDirectoryTransferBirthAsync(operationId, expectedBirths, token));
            }
            else
            {
                Assert.IsNotNull(deletion?.Request);
                Assert.AreEqual(!noWorkerReceiptBeforeRestart, deletion.Receipt is not null);
                Assert.AreEqual(!noWorkerReceiptBeforeRestart, deletion.AcceptedAt is not null);
            }
            Assert.AreEqual(sourceStillRemote, Directory.Exists(Path.Combine(sourceBackend, "tree")));
            if (sourceStillRemote)
                CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(Path.Combine(sourceBackend, original), token));
            var originalWorkerReceipt = deletion?.Receipt;
            if (interruptBeforeWorkerReceipt)
            {
                // The Worker has already committed. Observe its exact durable
                // receipt independently of the interrupted Host catalog.
                originalWorkerReceipt = await ((IMirrorPulseDirectoryTransferDeletionTransport)worker)
                    .DeleteDirectoryTransferSourceAsync(deletion!.Request!, token);
            }
            if (!restartDuringCopy)
            {
                byte[] targetBytes = webDav is null ? await File.ReadAllBytesAsync(Path.Combine(targetBackend, transferred), token) : webDav.Files[transferred];
                CollectionAssert.AreEqual(bytes, targetBytes);
            }
            Assert.IsTrue((await catalog.ReadNamespaceTransferStatusAsync(operationId, token))!.RootsFenced);
            if (restartStartedTarget)
                originalCopy = await catalog.ReadNamespaceDirectoryTransferCopyAsync(operationId, token);
            else if (interruptBeforeSdkPreparation)
            {
                var retainedCopy = await catalog.ReadNamespaceDirectoryTransferCopyAsync(operationId, token);
                var selected = originalTargets[^1];
                Assert.IsTrue(await runtime.ResumeDirectoryNamespaceTransferAsync(operationId, token));
                Assert.AreEqual(originalCreationStart, await catalog.ReadNamespaceBirthStartAsync(selected.Birth.OperationId, token));
                await AssertCompletedTransferAsync(runtime, work);
                var observed = await catalog.ReadNamespaceBirthObservationAsync(selected.Birth.OperationId, token);
                Assert.IsNotNull(observed);
                var receipt = callerCreationReceipts[selected.Birth.OperationId];
                Assert.AreEqual(new MirrorPulseLocalFileBinding(receipt.Binding.VolumeSerialNumber,
                    receipt.Binding.SyncRootFileId, receipt.Binding.LocalFileId), observed.LocalObject);
                var settledCopy = await catalog.ReadNamespaceDirectoryTransferCopyAsync(operationId, token);
                CollectionAssert.AreEqual(retainedCopy.Steps.Select(step => (step.EffectId, step.StartedAt, step.AcceptedAt)).ToArray(),
                    settledCopy.Steps.Select(step => (step.EffectId, step.StartedAt, step.AcceptedAt)).ToArray());
                var sourceDeletion = await catalog.ReadNamespaceDirectoryTransferSourceDeletionAsync(operationId, token);
                Assert.IsNotNull(sourceDeletion?.Receipt);
                Assert.IsTrue(await runtime.ResumeDirectoryNamespaceTransferAsync(operationId, token));
                var replayedDeletion = await catalog.ReadNamespaceDirectoryTransferSourceDeletionAsync(operationId, token);
                Assert.IsNotNull(replayedDeletion?.Receipt);
                Assert.AreEqual(sourceDeletion.StartedAt, replayedDeletion.StartedAt);
                Assert.AreEqual(sourceDeletion.AcceptedAt, replayedDeletion.AcceptedAt);
                Assert.AreEqual(sourceDeletion.Receipt.RequestFingerprint, replayedDeletion.Receipt.RequestFingerprint);
                Assert.AreEqual(sourceDeletion.Receipt.ReceiptId, replayedDeletion.Receipt.ReceiptId);
                CollectionAssert.AreEqual(sourceDeletion.Receipt.DeletedOriginals.ToArray(), replayedDeletion.Receipt.DeletedOriginals.ToArray());
                Assert.IsNotNull((await catalog.ReadNamespaceDirectoryTransferAcknowledgementAsync(operationId, token))?.AcknowledgedAt);
                string digest = await ReadSignedPackageDigestAsync();
                TestContext.WriteLine($"SignedDirectoryTransfer: packageSha256={digest}; startedTargetOrdinal={selectedTargetOrdinal}; absentBeforeSdk=True; originalStartRetained=True; originalCopyRetained=True; originalBindingVerified=True; sourceIntactBeforeRecovery=True; targetBytesVerified=True; originalAcknowledgementCompleted=True.");
                return;
            }
            if (webDav is null)
            {
                DateTimeOffset? originalAcknowledgementStart = null;
                MirrorPulseDirectoryTransferRetirement? firstRetirement = null;
                if (restartDuringTransfer)
                {
                    var started = await catalog.ReadNamespaceDirectoryTransferRetirementsAsync(operationId, token);
                    Assert.HasCount(noNativeStartsBeforeRestart ? 0 : 1, started);
                    firstRetirement = started.SingleOrDefault();
                    Assert.IsNull(firstRetirement?.RetiredAt);
                    Assert.IsNull(await catalog.ReadNamespaceDirectoryTransferAcknowledgementAsync(operationId, token));
                }
                else
                {
                    var ackCut = await Assert.ThrowsExactlyAsync<IOException>(async () => await runtime.ResumeDirectoryNamespaceTransferAsync(operationId, token));
                    Assert.AreEqual(acknowledgementInterruption, ackCut.Message);
                    var originalAck = await catalog.ReadNamespaceDirectoryTransferAcknowledgementAsync(operationId, token);
                    Assert.IsNotNull(originalAck);
                    Assert.IsNull(originalAck.AcknowledgedAt);
                    originalAcknowledgementStart = originalAck.StartedAt;
                    if (identityResolver is not null)
                    {
                        Assert.IsNull(await identityResolver.ResolveForPollAsync(sourceRoot, "tree", plan.Members[0].SourceRevision, token));
                        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
                            await identityResolver.ResolveAsync(sourceRoot, "tree", plan.Members[0].SourceRevision, token));
                    }
                    var remaining = await ReadTransferOriginalJournalIdsAsync(journal!, token);
                    Assert.IsTrue(originalNotifications.All(id => !remaining.Contains(id)));
                }
                await runtime.DisposeAsync();
                await using var newExecution = new MirrorPulseNamespaceExecutionSession();
                Assert.AreNotEqual(execution.RoleSid, newExecution.RoleSid);
                await using var newActor = new MirrorPulseNamespaceActor();
                await using var newWork = new MirrorPulseNamespaceWorkAdmission([sourceRoot.RootId, targetRoot.RootId]);
                var newTransport = new MirrorPulseNormalUserWorkerTransport(newExecution, worker, worker, worker, worker, worker);
                var newProvider = new MirrorPulseDemandProvider(router, newTransport, new MirrorPulseAdapterDirectoryPageSource(newTransport), newWork, catalog);
                var resumedCopyOrdinals = new List<int>();
                var preparedCopyOrdinals = new List<int>();
                var newTransfers = new MirrorPulseTransferWorkerServices(newTransport, newTransport, newTransport, newTransport,
                    worker.GetConnectedProtocolVersion, newTransport)
                {
                    DirectoryCopyCheckpoint = (checkpoint, ordinal, _) =>
                    {
                        if (checkpoint == MirrorPulseDirectoryTransferCopyCheckpoint.BeforeAcceptance) resumedCopyOrdinals.Add(ordinal);
                        if (checkpoint == MirrorPulseDirectoryTransferCopyCheckpoint.AfterPreparation) preparedCopyOrdinals.Add(ordinal);
                        return ValueTask.CompletedTask;
                    }
                };
                CloudLocalChangeFeed? reopenedJournal = null;
                Guid? lateDelete = null;
                var newFactory = new CfSharpMirrorPulseCloudRuntimeFactory(newProvider, newTransport, newTransport, newTransport, router, catalog,
                    worker.IsConnected, scheduler: scheduler, namespaceExecution: newExecution, namespaceActor: newActor, namespaceWork: newWork,
                    initializeNamespaceOnStart: true, transfers: newTransfers)
                {
                    TransferJournalReady = feed => reopenedJournal = feed,
                    TransferCreationReceiptReady = restartStartedTarget ? receipt => callerCreationReceipts.Add(receipt.OperationId, receipt) : null,
                    TransferSourceRetirementCheckpoint = async (checkpoint, _) =>
                    {
                        if (interruptBeforeNativeDelete && firstRetirement is not null && lateDelete is null &&
                            checkpoint == MirrorPulseTransferSourceRetirementCheckpoint.AfterNativeDeletion)
                            lateDelete = await WaitForRetiredTransferDeleteAsync(reopenedJournal!, firstRetirement.Projection.ItemId, token);
                    }
                };
                await using var newRuntime = newFactory.Create(paths);
                await newRuntime.StartAsync(token);
                Assert.HasCount(2, newRuntime.NamespaceStartupResults);
                if (restartDuringTransfer)
                {
                    Guid? pendingBirth = interruptBeforeObservation || interruptBeforeTargetStart || restartStartedTarget
                        ? originalTargets[^1].Birth.OperationId : null;
                    Assert.IsTrue(newRuntime.NamespaceStartupResults.All(root => !root.Admitted &&
                        (root.OperationId == operationId ||
                         pendingBirth is { } unobserved && root.RootId == targetRoot.RootId && root.OperationId == unobserved)));
                    var started = await catalog.ReadNamespaceDirectoryTransferRetirementsAsync(operationId, token);
                    Assert.HasCount(noNativeStartsBeforeRestart ? 0 : 1, started);
                    if (firstRetirement is not null)
                    {
                        var settled = started.Single();
                        Assert.AreEqual(!interruptBeforeNativeDelete, settled.RetiredAt is not null);
                        Assert.AreEqual(firstRetirement.StartedAt, settled.StartedAt);
                        Assert.AreEqual(firstRetirement.Projection, settled.Projection);
                        Assert.AreEqual(firstRetirement.EffectId, settled.EffectId);
                        Assert.AreEqual(firstRetirement.MemberId, settled.MemberId);
                    }
                    Assert.AreEqual(interruptBeforeNativeDelete || noNativeStartsBeforeRestart,
                        File.Exists(Path.Combine(paths.SyncRootPath, "Docs", original)));
                    Assert.IsNull(await catalog.ReadNamespaceDirectoryTransferAcknowledgementAsync(operationId, token));
                    Assert.IsTrue((await catalog.ReadNamespaceTransferStatusAsync(operationId, token))!.RootsFenced);
                    Assert.IsFalse(newWork.IsAdmitted(sourceRoot.RootId) || newWork.IsAdmitted(targetRoot.RootId));
                    if (originalTargetObservation is { } observation)
                    {
                        var settledTarget = await catalog.ReadNamespaceMemberAsync(observation.OperationId, token);
                        Assert.IsNotNull(settledTarget);
                        Assert.AreEqual(observation.LocalObject, settledTarget.LocalObject);
                        Assert.AreEqual(MirrorPulseNamespaceMemberOrigin.ProtectedBirth, settledTarget.Origin);
                        Assert.AreEqual(observation.OperationId, settledTarget.OriginId);
                        Assert.AreEqual(observation, await catalog.ReadNamespaceBirthObservationAsync(observation.OperationId, token));
                        Assert.IsNull(await catalog.ReadNamespaceDirectoryTransferSourceDeletionAsync(operationId, token));
                        CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(Path.Combine(sourceBackend, original), token));
                    }
                }
                else Assert.IsTrue(newRuntime.NamespaceStartupResults.All(root => root.Admitted && root.RecoveryCode is null));
                if (unreceiptedCopy && !durableCopyNegotiated)
                {
                    var failure = await Assert.ThrowsExactlyAsync<MirrorPulseMutationAmbiguousException>(
                        async () => await newRuntime.ResumeDirectoryNamespaceTransferAsync(operationId, token));
                    StringAssert.Contains(failure.Message, "correlated Worker receipt");
                    var retry = await catalog.ReadNamespaceDirectoryTransferCopyAsync(operationId, token);
                    CollectionAssert.AreEqual(originalCopy!.Steps.ToArray(), retry.Steps.ToArray());
                    Assert.IsEmpty(resumedCopyOrdinals);
                    Assert.IsFalse(Directory.Exists(Path.Combine(targetBackend, "copied", "deep")));
                    Assert.IsNull(await catalog.ReadNamespaceDirectoryTransferSourceDeletionAsync(operationId, token));
                    Assert.IsTrue((await catalog.ReadNamespaceTransferStatusAsync(operationId, token))!.RootsFenced);
                    Assert.IsFalse(newWork.IsAdmitted(sourceRoot.RootId) || newWork.IsAdmitted(targetRoot.RootId));
                    Assert.IsFalse((await catalog.ReadNamespaceInitializationsAsync(cancellationToken: token))
                        .Any(status => status.Intent.DirectoryTransferOperationId == operationId));
                    CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(Path.Combine(sourceBackend, original), token));
                    string digest = await ReadSignedPackageDigestAsync();
                    TestContext.WriteLine($"SignedDirectoryCopyRecovery: packageSha256={digest}; targetDirectoryExists=True; originalCopyUnreceipted=True; noLaterCopyStarted=True; sourceIntact=True; bothRootsFenced=True.");
                    return;
                }
                if (interruptBeforeObservation)
                {
                    var birth = originalTargets[^1];
                    var receipt = callerCreationReceipts[birth.Birth.OperationId];
                    Assert.AreEqual(birth, await catalog.ReadNamespaceDirectoryTransferBirthAsync(operationId, birth.Ordinal, token));
                    var observation = await catalog.ReadNamespaceBirthObservationAsync(birth.Birth.OperationId, token);
                    Assert.IsNotNull(observation);
                    Assert.AreEqual(new MirrorPulseLocalFileBinding(receipt.Binding.VolumeSerialNumber,
                        receipt.Binding.SyncRootFileId, receipt.Binding.LocalFileId), observation.LocalObject);
                    Assert.AreEqual(birth.Plan.ItemId, observation.ItemId);
                    Assert.AreEqual(birth.Plan.RemoteId, observation.RemoteId);
                    Assert.AreEqual(birth.Birth.IsDirectory, observation.IsDirectory);
                    Assert.AreEqual(originalCreationStart, await catalog.ReadNamespaceBirthStartAsync(birth.Birth.OperationId, token));
                    Assert.IsNotNull(await catalog.ReadNamespaceMemberAsync(birth.Birth.OperationId, token));
                    Assert.IsNull(await catalog.ReadNamespaceDirectoryTransferSourceDeletionAsync(operationId, token));
                    var status = (await catalog.ReadNamespaceTransferStatusAsync(operationId, token))!;
                    Assert.IsTrue(status.RootsFenced);
                    Assert.IsNull(status.PendingTargetBinding);
                    Assert.AreEqual(status, (await catalog.ReadPendingNamespaceTransferStatusesAsync(sourceRoot.RootId, token)).Single());
                    Assert.AreEqual(status, (await catalog.ReadPendingNamespaceTransferStatusesAsync(targetRoot.RootId, token)).Single());
                    Assert.IsFalse(newWork.IsAdmitted(sourceRoot.RootId) || newWork.IsAdmitted(targetRoot.RootId));
                    CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(Path.Combine(sourceBackend, original), token));
                }
                if (interruptBeforeNativeDelete)
                {
                    Assert.IsNotNull(reopenedJournal);
                    while ((await reopenedJournal.BeginScanAsync(token)).RequiresFullRescan)
                        await Task.Delay(25, token);
                }
                if (interruptBeforeTargetStart)
                {
                    var selected = originalTargets[^1];
                    var disabledRoot = selectedTargetOrdinal == 0 ? sourceRoot : targetRoot;
                    var copyBeforeDisable = await catalog.ReadNamespaceDirectoryTransferCopyAsync(operationId, token);
                    var auditsBeforeDisable = (await catalog.ReadNamespaceInitializationsAsync(cancellationToken: token))
                        .Where(status => status.Intent.DirectoryTransferOperationId == operationId).Select(status => status.Intent.OperationId).ToArray();
                    var disabled = await catalog.SetInstanceEnabledAsync(disabledRoot.InstanceId, false, token);
                    Assert.AreEqual(RootRegistrationState.Disabled, disabled.Roots.Single(root => root.RootId == disabledRoot.RootId).State);
                    Assert.AreEqual(RootRegistrationState.Active, router.FindRegistration(disabledRoot.RootId)!.State,
                        "A stale active router and live Worker must not override the current catalog's disabled state.");
                    try
                    {
                        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
                            await newRuntime.ResumeDirectoryNamespaceTransferAsync(operationId, token));
                        Assert.IsNull(await catalog.ReadNamespaceBirthStartAsync(selected.Birth.OperationId, token));
                        Assert.IsNull(await catalog.ReadNamespaceBirthObservationAsync(selected.Birth.OperationId, token));
                        Assert.IsNull(await catalog.ReadNamespaceDirectoryTransferSourceDeletionAsync(operationId, token));
                        Assert.IsFalse(Directory.Exists(Path.Combine(paths.SyncRootPath, selected.Birth.RelativePath)));
                        Assert.IsFalse(newWork.IsAdmitted(sourceRoot.RootId) || newWork.IsAdmitted(targetRoot.RootId));
                        Assert.HasCount(2, await catalog.ReadNamespaceDispatchFencedRootsAsync(token));
                        Assert.AreEqual(selected, await catalog.ReadNamespaceDirectoryTransferBirthAsync(operationId, selected.Ordinal, token));
                        var unchangedCopy = await catalog.ReadNamespaceDirectoryTransferCopyAsync(operationId, token);
                        CollectionAssert.AreEqual(copyBeforeDisable.Steps.Select(step => (step.EffectId, step.StartedAt, step.AcceptedAt)).ToArray(),
                            unchangedCopy.Steps.Select(step => (step.EffectId, step.StartedAt, step.AcceptedAt)).ToArray());
                        CollectionAssert.AreEqual(auditsBeforeDisable, (await catalog.ReadNamespaceInitializationsAsync(cancellationToken: token))
                            .Where(status => status.Intent.DirectoryTransferOperationId == operationId).Select(status => status.Intent.OperationId).ToArray());
                        CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(Path.Combine(sourceBackend, original), token));
                        CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(Path.Combine(targetBackend, transferred), token));
                    }
                    finally { _ = await catalog.SetInstanceEnabledAsync(disabledRoot.InstanceId, true, token); }
                    var proposedStart = new MirrorPulseNamespaceBirthStart(1, selected.Birth.OperationId, DateTimeOffset.UtcNow);
                    await Assert.ThrowsExactlyAsync<FileNotFoundException>(() =>
                        catalog.RecordReactivatedDirectoryTransferBirthStartAsync(proposedStart,
                            new(Guid.NewGuid(), Guid.NewGuid(), newExecution.RoleSid.Value), token));
                    if (selectedTargetOrdinal == 0)
                    {
                        await ExecuteTransferPublicationFixtureSqlAsync(paths,
                            $"CREATE TRIGGER fail_directory_target_start BEFORE INSERT ON namespace_birth_starts " +
                            $"WHEN NEW.operation_id='{selected.Birth.OperationId:D}' BEGIN SELECT RAISE(ABORT,'directory-target-start-rollback'); END;", token);
                        try
                        {
                            var fault = await Assert.ThrowsExactlyAsync<SqliteException>(async () =>
                                await newRuntime.ResumeDirectoryNamespaceTransferAsync(operationId, token));
                            StringAssert.Contains(fault.Message, "directory-target-start-rollback");
                            Assert.IsNull(await catalog.ReadNamespaceBirthStartAsync(selected.Birth.OperationId, token));
                            Assert.IsNull(await catalog.ReadNamespaceBirthObservationAsync(selected.Birth.OperationId, token));
                            Assert.IsFalse(Directory.Exists(Path.Combine(paths.SyncRootPath, selected.Birth.RelativePath)));
                            Assert.IsNull(await catalog.ReadNamespaceDirectoryTransferSourceDeletionAsync(operationId, token));
                            Assert.HasCount(2, await catalog.ReadNamespaceDispatchFencedRootsAsync(token));
                            Assert.AreEqual(selected, await catalog.ReadNamespaceDirectoryTransferBirthAsync(operationId, selected.Ordinal, token));
                            CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(Path.Combine(sourceBackend, original), token));
                        }
                        finally
                        {
                            await ExecuteTransferPublicationFixtureSqlAsync(paths, "DROP TRIGGER fail_directory_target_start;", token);
                        }
                    }
                }
                if (restartStartedTarget && selectedTargetOrdinal == 0)
                {
                    await ExecuteTransferPublicationFixtureSqlAsync(paths, """
                        CREATE TRIGGER fail_started_directory_recovery BEFORE INSERT ON namespace_directory_transfer_start_recoveries
                        BEGIN SELECT RAISE(ABORT,'directory-start-recovery-rollback'); END;
                        """, token);
                    var selected = originalTargets[^1];
                    try
                    {
                        var fault = await Assert.ThrowsExactlyAsync<SqliteException>(async () =>
                            await newRuntime.ResumeDirectoryNamespaceTransferAsync(operationId, token));
                        StringAssert.Contains(fault.Message, "directory-start-recovery-rollback");
                        Assert.AreEqual(originalCreationStart, await catalog.ReadNamespaceBirthStartAsync(selected.Birth.OperationId, token));
                        Assert.IsNull(await catalog.ReadNamespaceBirthObservationAsync(selected.Birth.OperationId, token));
                        Assert.IsFalse(Directory.Exists(Path.Combine(paths.SyncRootPath, selected.Birth.RelativePath)));
                        Assert.IsNull(await catalog.ReadNamespaceDirectoryTransferSourceDeletionAsync(operationId, token));
                        Assert.HasCount(2, await catalog.ReadNamespaceDispatchFencedRootsAsync(token));
                        CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(Path.Combine(sourceBackend, original), token));
                    }
                    finally
                    {
                        await ExecuteTransferPublicationFixtureSqlAsync(paths, "DROP TRIGGER fail_started_directory_recovery;", token);
                    }
                }
                Assert.IsTrue(await newRuntime.ResumeDirectoryNamespaceTransferAsync(operationId, token));
                var recoveredAck = await catalog.ReadNamespaceDirectoryTransferAcknowledgementAsync(operationId, token);
                Assert.IsNotNull(recoveredAck?.AcknowledgedAt);
                if (originalAcknowledgementStart is { } ackStart) Assert.AreEqual(ackStart, recoveredAck.StartedAt);
                if (restartDuringTransfer)
                {
                    var audits = (await catalog.ReadNamespaceInitializationsAsync(cancellationToken: token))
                        .Where(status => status.Intent.DirectoryTransferOperationId == operationId).ToArray();
                    Assert.HasCount(interruptBeforeTargetStart && selectedTargetOrdinal == 0 ? 4 : 2, audits);
                    CollectionAssert.AreEquivalent(new[] { sourceRoot.RootId, targetRoot.RootId },
                        audits.Select(status => status.Completion!.ScopeRoot!.Value).Distinct().ToArray());
                    Assert.IsTrue(audits.All(status => status.Completion?.RoleSid == newExecution.RoleSid.Value));
                    if (restartDuringCopy)
                    {
                        var copy = await catalog.ReadNamespaceDirectoryTransferCopyAsync(operationId, token);
                        var completedTarget = audits.Single(status => status.Completion!.ScopeRoot == targetRoot.RootId).Completion!;
                        DateTimeOffset latestAudit = audits.Max(status => status.Completion!.CompletedAt);
                        CollectionAssert.AreEqual(plan.Members.Select(member => member.CopyOperationId).ToArray(),
                            copy.Steps.Select(step => step.EffectId).ToArray());
                        int acceptedPrefix = copyCut == MirrorPulseDirectoryTransferCopyCheckpoint.AfterAcceptance ? 1 : 0;
                        int startedPrefix = firstCopyStarted ? 1 : 0;
                        CollectionAssert.AreEqual(originalCopy!.Steps.Take(acceptedPrefix).ToArray(), copy.Steps.Take(acceptedPrefix).ToArray());
                        CollectionAssert.AreEqual(Enumerable.Range(acceptedPrefix, plan.Members.Count - acceptedPrefix).ToArray(),
                            resumedCopyOrdinals.ToArray());
                        Assert.IsTrue(copy.Steps.Skip(startedPrefix).All(step => step.StartedAt >= latestAudit && step.AcceptedAt >= step.StartedAt));
                        if (preparedCopy || preparedCopyNegotiated)
                        {
                            CollectionAssert.AreEqual(Enumerable.Range(startedPrefix, plan.Members.Count - startedPrefix).ToArray(),
                                preparedCopyOrdinals.ToArray());
                            Assert.IsTrue(copy.Steps.All(step => step.PreparationSelected && step.Durable &&
                                step.AcceptedAt >= step.StartedAt && step.AcceptedRevision is not null));
                            Assert.IsTrue(copy.Steps.Skip(acceptedPrefix).All(step => step.AcceptedAt >= latestAudit));
                        }
                        if (durableCopyNegotiated && firstCopyStarted) Assert.AreEqual(originalCopy.Steps[0].StartedAt, copy.Steps[0].StartedAt);
                        if (originalCopiedRevision is not null) Assert.AreEqual(originalCopiedRevision, copy.Steps[0].AcceptedRevision);
                        for (int ordinal = 0; ordinal < plan.Members.Count; ordinal++)
                        {
                            var targetBirth = await catalog.ReadNamespaceDirectoryTransferBirthAsync(operationId, ordinal, token);
                            Assert.IsNotNull(targetBirth);
                            Assert.AreEqual(completedTarget.OperationId, targetBirth.RecoveryInitializationId);
                        }
                    }
                    if (interruptDuringPublication)
                    {
                        var targetAudit = audits.Where(status => status.Completion!.ScopeRoot == targetRoot.RootId)
                            .OrderByDescending(status => status.Completion!.CompletedAt).First().Completion!;
                        Assert.IsTrue(originalTargets.All(birth => birth.RecoveryInitializationId is null));
                        if (restartStartedTarget)
                        {
                            var selected = originalTargets[^1];
                            Assert.AreEqual(originalCreationStart, await catalog.ReadNamespaceBirthStartAsync(selected.Birth.OperationId, token));
                            Assert.AreEqual(newExecution.RoleSid.Value, await catalog.ReadDirectoryTransferCreationRoleAsync(selected.Birth.OperationId, token));
                            Assert.IsTrue(audits.All(row => row.Intent.DirectoryTransferStartedBirthId == selected.Birth.OperationId &&
                                row.Intent.PreparedAt >= originalCreationStart!.StartedAt));
                            var receipt = callerCreationReceipts[selected.Birth.OperationId];
                            var observation = await catalog.ReadNamespaceBirthObservationAsync(selected.Birth.OperationId, token);
                            Assert.IsNotNull(observation);
                            Assert.AreEqual(new MirrorPulseLocalFileBinding(receipt.Binding.VolumeSerialNumber,
                                receipt.Binding.SyncRootFileId, receipt.Binding.LocalFileId), observation.LocalObject);
                            var completedCopy = await catalog.ReadNamespaceDirectoryTransferCopyAsync(operationId, token);
                            CollectionAssert.AreEqual(originalCopy!.Steps.Select(step => (step.EffectId, step.StartedAt, step.AcceptedAt)).ToArray(),
                                completedCopy.Steps.Select(step => (step.EffectId, step.StartedAt, step.AcceptedAt)).ToArray());
                        }
                        if (interruptBeforeTargetStart)
                        {
                            var originalStart = await catalog.ReadNamespaceBirthStartAsync(originalTargets[^1].Birth.OperationId, token);
                            Assert.IsNotNull(originalStart);
                            Assert.IsTrue(originalStart.StartedAt >= audits.Max(status => status.Completion!.CompletedAt));
                            var sourceAudit = audits.Where(status => status.Completion!.ScopeRoot == sourceRoot.RootId)
                                .OrderByDescending(status => status.Completion!.CompletedAt).First().Completion!;
                            Assert.AreEqual(new MirrorPulseDirectoryTransferTargetActivation(sourceAudit.OperationId,
                                targetAudit.OperationId, targetAudit.RoleSid), originalStart.DirectoryTransferActivation);
                            Assert.IsFalse((await catalog.RecordNamespaceBirthStartAsync(originalStart, token)).NewlyRecorded);
                        }
                        for (int ordinal = originalTargets.Count; ordinal < plan.Members.Count; ordinal++)
                        {
                            var birth = await catalog.ReadNamespaceDirectoryTransferBirthAsync(operationId, ordinal, token);
                            Assert.IsNotNull(birth);
                            Assert.AreEqual(targetAudit.OperationId, birth.RecoveryInitializationId);
                            Assert.AreEqual(targetAudit.RoleSid, birth.Birth.RoleSid);
                            Assert.IsTrue(birth.Birth.PreparedAt >= targetAudit.CompletedAt);
                        }
                        var accepted = await catalog.ReadNamespaceDirectoryTransferSourceDeletionAsync(operationId, token);
                        Assert.IsNotNull(accepted);
                        Assert.IsTrue(accepted.StartedAt >= targetAudit.CompletedAt);
                    }
                    var retirements = await catalog.ReadNamespaceDirectoryTransferRetirementsAsync(operationId, token);
                    Assert.HasCount(3, retirements);
                    Assert.IsTrue(retirements.Where(row => interruptBeforeNativeDelete || row.Ordinal != firstRetirement?.Ordinal)
                        .All(row => row.ParentProtection?.Context.Protection.RoleSid == newExecution.RoleSid.Value));
                    if (interruptAfterWorkerDelete)
                    {
                        Assert.IsNotNull(retirements[0].Projection.OfficialLocalFileId);
                        Assert.IsNull(retirements[0].RecoveredOfficialLocalFileId);
                    }
                    if (firstRetirement is not null)
                    {
                        var finishedFirst = retirements.Single(row => row.Ordinal == firstRetirement.Ordinal);
                        Assert.AreEqual(firstRetirement.Projection, finishedFirst.Projection);
                        Assert.AreEqual(firstRetirement.StartedAt, finishedFirst.StartedAt);
                        if (interruptBeforeNativeDelete)
                        {
                            Assert.IsNull(firstRetirement.Projection.OfficialLocalFileId);
                            Assert.IsNotNull(finishedFirst.RecoveredOfficialLocalFileId);
                            Assert.IsNotNull(lateDelete);
                            DateTimeOffset acknowledgementDeadline = DateTimeOffset.UtcNow.AddSeconds(12);
                            MirrorPulseDirectoryTransferLateAcknowledgement? late;
                            do
                            {
                                late = await catalog.ReadDirectoryTransferLateAcknowledgementAsync(lateDelete.Value, token);
                                if (late?.AcknowledgedAt is null) await Task.Delay(25, token);
                            } while (late?.AcknowledgedAt is null && DateTimeOffset.UtcNow < acknowledgementDeadline);
                            Assert.IsNotNull(late?.AcknowledgedAt, "The late original Delete must settle with the recovered SDK local file ID.");
                            Assert.AreEqual(operationId, late.TransferId);
                            Assert.DoesNotContain(lateDelete.Value, await ReadTransferOriginalJournalIdsAsync(reopenedJournal!, token));
                        }
                    }
                }
                Assert.IsTrue((await catalog.ReadNamespaceTransferStatusAsync(operationId, token))!.JournalAcknowledged);
                await AssertCompletedTransferAsync(newRuntime, newWork);
                if (restartStartedTarget)
                {
                    string digest = await ReadSignedPackageDigestAsync();
                    TestContext.WriteLine($"SignedDirectoryTransfer: packageSha256={digest}; restartedTargetOrdinal={selectedTargetOrdinal}; absentBeforeSdk=True; bothOriginalRootsAudited=True; startWriteRollbackVerified={selectedTargetOrdinal == 0}; originalStartRetained=True; originalCopyRetained=True; originalBindingVerified=True; sourceIntactBeforeRecovery=True; targetBytesVerified=True; acknowledgementAcrossRoles=True.");
                }
                if (identityResolver is not null)
                    await AssertSameBackendSuccessorAsync(identityResolver, newProvider, newRuntime);
            }
            else
            {
                Assert.IsTrue(await runtime.ResumeDirectoryNamespaceTransferAsync(operationId, token));
                await AssertCompletedTransferAsync(runtime, work);
            }

            async Task AssertSameBackendSuccessorAsync(MirrorPulseRemoteIdentityResolver resolver, MirrorPulseDemandProvider restartedProvider,
                IMirrorPulseCloudRuntime restartedRuntime)
            {
                var originalRetirements = await catalog.ReadNamespaceDirectoryTransferRetirementsAsync(operationId, token);
                string[] backendPaths = ["tree", "tree/deep", original];
                byte[] replacement = [2, 3, 5, 7, 11, 13, 17];
                Directory.CreateDirectory(Path.Combine(sourceBackend, "tree", "deep"));
                await File.WriteAllBytesAsync(Path.Combine(sourceBackend, original), replacement, token);
                CloudPlaceholderIdentity parentIdentity = rootIdentity;
                string parentPath = "Docs";
                foreach (string backendPath in backendPaths)
                {
                    string projectedPath = "Docs/" + backendPath;
                    var retirement = originalRetirements.Single(row => row.Projection.RelativePath.Replace('\\', '/') == projectedPath);
                    var originalProjection = retirement.Projection;
                    var baseIdentity = router.CreateFileIdentity(sourceRoot.InstanceId, sourceRoot.UniquenessKey, backendPath);
                    Assert.AreEqual(baseIdentity.RemoteId, originalProjection.RemoteId);
                    string? revision = await worker.StatAsync(new(sourceRoot.InstanceId, backendPath, sourceRoot.UniquenessKey), token);
                    Assert.IsNotNull(revision);
                    await restartedProvider.FetchChildrenAsync(parentPath, parentIdentity.Encode(), null, token);
                    var successor = await restartedRuntime.InspectNamespaceMemberAsync(projectedPath, backendPath != original, token);
                    var identity = await catalog.ReadNamespaceMemberIdentityAsync(successor.MemberId, token);
                    Assert.AreNotEqual(originalProjection.ItemId, identity.ItemId);
                    Assert.AreNotEqual(originalProjection.RemoteId, identity.RemoteId);
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
                        await resolver.RequireCurrentAsync(sourceRoot, new CloudPlaceholderIdentity(originalProjection.ItemId,
                            originalProjection.RemoteId, originalProjection.RemoteRevision), token));
                    parentIdentity = await resolver.ReadCurrentAsync(sourceRoot, backendPath, revision, token);
                    Assert.AreEqual(identity.ItemId, parentIdentity.ItemId);
                    Assert.AreEqual(identity.RemoteId, parentIdentity.RemoteId);
                    var selected = await catalog.ReadRemoteIdentityGenerationAsync(sourceRoot.RootId, baseIdentity.ItemId, token);
                    Assert.IsNotNull(selected);
                    Assert.AreEqual(operationId, selected.TransferOperationId);
                    Assert.AreEqual(retirement.EffectId, selected.RetirementOperationId);
                    Assert.AreEqual(retirement.NameEpoch, selected.RetiredNameEpoch);
                    Assert.AreEqual(parentIdentity.ItemId, selected.ItemId);
                    retainedSuccessors.Add(selected);
                    parentPath = projectedPath;
                }
                CollectionAssert.AreEqual(replacement, await File.ReadAllBytesAsync(Path.Combine(paths.SyncRootPath, "Docs", original), token));
                CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(Path.Combine(paths.SyncRootPath, "Archive", transferred), token));
                Assert.IsTrue(await restartedRuntime.ResumeDirectoryNamespaceTransferAsync(operationId, token));
                CollectionAssert.AreEqual(replacement, await File.ReadAllBytesAsync(Path.Combine(sourceBackend, original), token));
            }

            async Task AssertCompletedTransferAsync(IMirrorPulseCloudRuntime current, MirrorPulseNamespaceWorkAdmission currentWork)
            {
                var replayed = await catalog.ReadNamespaceDirectoryTransferSourceDeletionAsync(operationId, token);
                Assert.IsNotNull(replayed?.Receipt);
                foreach (var birth in originalTargets)
                {
                    Assert.AreEqual(birth, await catalog.ReadNamespaceDirectoryTransferBirthAsync(operationId, birth.Ordinal, token));
                    var identity = await catalog.ReadNamespaceMemberIdentityAsync(birth.Birth.OperationId, token);
                    Assert.AreEqual(birth.Plan.ItemId, identity.ItemId);
                    Assert.AreEqual(birth.Plan.RemoteId, identity.RemoteId);
                }
                if (deletion is not null)
                {
                    Assert.AreEqual(deletion.StartedAt, replayed.StartedAt);
                    Assert.AreEqual(deletion.Request!.RequestFingerprint, replayed.Receipt.RequestFingerprint);
                }
                if (originalWorkerReceipt is not null)
                {
                    Assert.AreEqual(originalWorkerReceipt.ReceiptId, replayed.Receipt.ReceiptId);
                    if (deletion!.AcceptedAt is not null) Assert.AreEqual(deletion.AcceptedAt, replayed.AcceptedAt);
                    CollectionAssert.AreEqual(originalWorkerReceipt.DeletedOriginals.ToArray(), replayed.Receipt.DeletedOriginals.ToArray());
                }
                Assert.HasCount(3, replayed.Receipt.DeletedOriginals);
                Assert.IsFalse(Directory.Exists(Path.Combine(sourceBackend, "tree")));
                var completed = await catalog.ReadNamespaceTransferStatusAsync(operationId, token);
                Assert.IsNotNull(completed);
                Assert.IsTrue(completed.Completed && completed.IsDirectory);
                Assert.IsFalse(completed.RootsFenced);
                Assert.IsTrue(currentWork.IsAdmitted(sourceRoot.RootId) && currentWork.IsAdmitted(targetRoot.RootId));
                Assert.IsEmpty(await catalog.ReadPendingNamespaceTransferStatusesAsync(targetRoot.RootId, token));
                Assert.HasCount(3, await catalog.ReadNamespaceDirectoryTransferRetirementsAsync(operationId, token));
                var anchor = await current.InspectNamespaceMemberAsync(string.Empty, true, token);
                var auditedSource = await catalog.ReadNamespaceCurrentRootSnapshotAsync(anchor.MemberId, sourceRoot.RootId, token);
                Assert.HasCount(3, auditedSource.RetiredTransferMembers!);
                Assert.IsTrue(auditedSource.RetiredTransferMembers!.All(retirement => retirement.TransferId == operationId));
                await Assert.ThrowsExactlyAsync<FileNotFoundException>(() => catalog.ReadNamespaceMemberLocationAsync(source.MemberId, token));
                Assert.IsFalse(Directory.Exists(Path.Combine(paths.SyncRootPath, "Docs", "tree")));
                var published = await current.InspectNamespaceMemberAsync("Archive/copied", true, token);
                Assert.AreEqual(completed.TargetMemberId, published.MemberId);
                CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(Path.Combine(paths.SyncRootPath, "Archive", transferred), token));
                Assert.IsTrue(await current.ResumeDirectoryNamespaceTransferAsync(operationId, token));
                Assert.AreEqual(completed, await catalog.ReadNamespaceTransferStatusAsync(operationId, token));
                if (verifySameBackendSuccessor || interruptBeforeSdkPreparation) return;
                string digest = await ReadSignedPackageDigestAsync();
                if (preparedCopy)
                {
                    TestContext.WriteLine($"SignedPreparedDirectoryCopy: packageSha256={digest}; checkpoint={copyCut}; initialHostStart={firstCopyStarted}; initialBackendTarget={firstCopyPublished}; originalCopyEffects=3; currentAudits=2; sourceIntactBeforeRecovery=True; targetBytesVerified=True; acknowledgementAcrossRoles=True.");
                }
                else if (unreceiptedCopy)
                {
                    Assert.IsTrue(durableCopyNegotiated);
                    Assert.IsNotNull(originalCopiedRevision);
                    TestContext.WriteLine($"SignedDirectoryCopyRecovery: packageSha256={digest}; durableCopyNegotiated=True; originalStartRetained=True; originalReceiptRevisionRetained=True; copyEffectsRetained=3; currentRootAudits=2; sourceIntactBeforeRecovery=True; bothRootsFenced=True; targetBytesVerified=True; acknowledgementAcrossRoles=True.");
                }
                else if (restartDuringCopy)
                {
                    TestContext.WriteLine($"SignedDirectoryCopyRecovery: packageSha256={digest}; acceptedBeforeRestart={originalCopy!.Steps.Count(step => step.AcceptedAt is not null)}; copyEffectsRetained=3; onlyUnstartedEffectsDispatched=True; remainderStartedAfterBothRootAudits=True; sourceIntactBeforeRecovery=True; bothRootsFenced=True; reopenedRoots=True; targetBytesVerified=True; acknowledgementAcrossRoles=True.");
                }
                else if (interruptBeforeObservation)
                {
                    TestContext.WriteLine($"SignedDirectoryTransfer: packageSha256={digest}; unobservedTargetOrdinal={selectedTargetOrdinal}; originalPublicReceiptRecovered=True; originalBindingRetained=True; originalStartRetained=True; sourceIntactBeforeRecovery=True; targetBytesVerified=True; acknowledgementAcrossRoles=True.");
                }
                else if (interruptBeforeTargetStart)
                {
                    TestContext.WriteLine($"SignedDirectoryTransfer: packageSha256={digest}; selectedTargetOrdinal={selectedTargetOrdinal}; originalBirthRetained=True; disabledRoot={(selectedTargetOrdinal == 0 ? "Source" : "Target")}; disabledResumeRejected=True; originalCopyRetained=True; bothRootAuditsBeforeStart=True; startWriteRollbackVerified={selectedTargetOrdinal == 0}; firstStartImmutable=True; targetBytesVerified=True; acknowledgementAcrossRoles=True.");
                }
                else if (interruptBeforeRegistration)
                {
                    TestContext.WriteLine($"SignedDirectoryTransfer: packageSha256={digest}; observedBirthRegisteredAtStartup=True; originalBindingRetained=True; twoBirthsUnderAuditedRole=True; sourceIntactBeforeRecovery=True; bothRootsFenced=True; reopenedRoots=True; targetBytesVerified=True; acknowledgementAcrossRoles=True.");
                }
                else if (interruptDuringPublication)
                {
                    TestContext.WriteLine($"SignedDirectoryTransfer: packageSha256={digest}; firstBirthRetained=True; twoBirthsUnderAuditedRole=True; sourceIntactBeforeRecovery=True; bothRootsFenced=True; reopenedRoots=True; targetBytesVerified=True; acknowledgementAcrossRoles=True.");
                }
                else if (interruptBeforeWorkerStart)
                {
                    TestContext.WriteLine($"SignedDirectoryTransfer: packageSha256={digest}; publishedBirthsRetained=3; sourceIntactBeforeWorkerStart=True; bothRootsFenced=True; reopenedRoots=True; targetBytesVerified=True; acknowledgementAcrossRoles=True.");
                }
                else if (interruptBeforeWorkerDispatch)
                {
                    TestContext.WriteLine($"SignedDirectoryTransfer: packageSha256={digest}; sourceIntactBeforeWorkerDispatch=True; originalWorkerRequestRetained=True; bothRootsFenced=True; reopenedRoots=True; targetBytesVerified=True; acknowledgementAcrossRoles=True.");
                }
                else if (interruptBeforeWorkerReceipt)
                {
                    TestContext.WriteLine($"SignedDirectoryTransfer: packageSha256={digest}; workerResultBeforeHostReceipt=True; exactWorkerReceiptReplayed=True; nativeStartsBeforeRestart=0; bothRootsFenced=True; reopenedRoots=True; targetBytesVerified=True; acknowledgementAcrossRoles=True.");
                }
                else if (interruptAfterWorkerDelete)
                {
                    TestContext.WriteLine($"SignedDirectoryTransfer: packageSha256={digest}; originalWorkerDeleteAccepted=True; nativeStartsBeforeRestart=0; bothRootsFenced=True; reopenedRoots=True; targetBytesVerified=True; acknowledgementAcrossRoles=True.");
                }
                else if (interruptBeforeNativeDelete)
                {
                    TestContext.WriteLine($"SignedDirectoryTransfer: packageSha256={digest}; liveOriginalSurvivedRestart=True; originalStartRetained=True; sdkLocalFileIdRecovered=True; lateDeleteAcknowledged=True; bothRootsFenced=True; reopenedRoots=True; targetBytesVerified=True; acknowledgementAcrossRoles=True.");
                }
                else if (restartCut is not null)
                {
                    TestContext.WriteLine($"SignedDirectoryTransfer: packageSha256={digest}; originalNativeRetirementSettled=True; originalStartRetained=True; bothRootsFenced=True; reopenedRoots=True; targetBytesVerified=True; acknowledgementAcrossRoles=True.");
                }
                else if (webDav is null)
                {
                    TestContext.WriteLine($"SignedDirectoryTransfer: packageSha256={digest}; distinctSingleRootInstances=True; sourceMembers=3; atomicSourceReceipt=True; interruptedNativeRetirement=True; reopenedRoots=True; targetBytesVerified=True; acknowledgementAcrossRoles=True.");
                }
                else
                {
                    Assert.IsFalse(worker.SupportsAtomicDirectoryDeletion(targetRoot.InstanceId));
                    var reverseParent = await current.InspectNamespaceMemberAsync("Docs", true, token);
                    Guid reverseId = Guid.NewGuid();
                    int before = webDav.MutationRequests;
                    var denied = await Assert.ThrowsExactlyAsync<NotSupportedException>(async () =>
                        await current.PrepareDirectoryNamespaceTransferAsync(reverseId, published.MemberId, reverseParent.MemberId, "reverse", token));
                    StringAssert.Contains(denied.Message, "cannot safely retire a remote directory transfer");
                    Assert.IsNull(await catalog.ReadNamespaceTransferStatusAsync(reverseId, token));
                    Assert.AreEqual(before, webDav.MutationRequests);
                    Assert.IsFalse(Directory.Exists(Path.Combine(sourceBackend, "reverse")));
                    CollectionAssert.AreEqual(bytes, webDav.Files[transferred]);
                    Assert.IsTrue(currentWork.IsAdmitted(sourceRoot.RootId) && currentWork.IsAdmitted(targetRoot.RootId));
                    await using var webDavPackageSource = File.OpenRead(webDavPackage!);
                    string webDavDigest = Convert.ToHexString(await SHA256.HashDataAsync(webDavPackageSource, token));
                    TestContext.WriteLine($"SignedCrossPackageDirectoryTransfer: localSha256={digest}; webDavSha256={webDavDigest}; targetBytesVerified=True; reverseRejectedBeforeAdmission=True; reverseSourcePreserved=True.");
                }
            }
        }

        async Task<string> ReadSignedPackageDigestAsync()
        {
            await using var packageSource = File.OpenRead(package);
            return Convert.ToHexString(await SHA256.HashDataAsync(packageSource, token));
        }
    }
}
