using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using CfSharp;
using MirrorPulse.Adapter.Sdk;
using MirrorPulse.Core;
using MirrorPulse.Core.Caching;
using MirrorPulse.Core.CloudFiles;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Conflicts;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Diagnostics;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp;

public interface IMirrorPulseCloudRuntime : IAsyncDisposable
{
    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<bool> PrepareDirectoryNamespaceTransferAsync(Guid operationId, Guid memberId,
        Guid targetParentMemberId, string name, CancellationToken token) => ValueTask.FromResult(false);
    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<bool> ResumeDirectoryNamespaceTransferAsync(Guid operationId, CancellationToken token) => ValueTask.FromResult(false);

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceTransferCopy> PrepareNamespaceTransferAsync(Guid operationId, Guid memberId,
        Guid targetParentMemberId, string name, CancellationToken token) => ValueTask.FromException<MirrorPulseNamespaceTransferCopy>(
            new NotSupportedException("This runtime does not prepare original file transfers."));
    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceTransferCopy> CopyNamespaceTransferAsync(Guid operationId, CancellationToken token) =>
        ValueTask.FromException<MirrorPulseNamespaceTransferCopy>(new NotSupportedException("This runtime does not copy original file transfers."));
    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceTransferCopy> VerifyNamespaceTransferTargetAsync(Guid operationId, CancellationToken token) =>
        ValueTask.FromException<MirrorPulseNamespaceTransferCopy>(new NotSupportedException("This runtime does not verify original transfer targets."));
    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceTransferCopy> PrepareNamespaceTransferTargetBirthAsync(Guid operationId, CancellationToken token) =>
        ValueTask.FromException<MirrorPulseNamespaceTransferCopy>(new NotSupportedException("This runtime does not prepare original transfer target births."));
    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceTransferCopy> PublishNamespaceTransferTargetAsync(Guid operationId, CancellationToken token) =>
        ValueTask.FromException<MirrorPulseNamespaceTransferCopy>(new NotSupportedException("This runtime does not publish original transfer targets."));
    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceTransferCopy> DeleteNamespaceTransferSourceAsync(Guid operationId, CancellationToken token) =>
        ValueTask.FromException<MirrorPulseNamespaceTransferCopy>(new NotSupportedException("This runtime does not delete original transfer sources."));
    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceRetirement> RetireNamespaceTransferSourceAsync(Guid operationId, CancellationToken token) =>
        ValueTask.FromException<MirrorPulseNamespaceRetirement>(new NotSupportedException("This runtime does not retire original transfer sources."));
    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceTransferCopy> CompleteNamespaceTransferAsync(Guid operationId, CancellationToken token) =>
        ValueTask.FromException<MirrorPulseNamespaceTransferCopy>(new NotSupportedException("This runtime does not complete original file transfers."));
    ValueTask<MirrorPulseNamespaceTransferCopy> ReadNamespaceTransferAsync(Guid operationId, CancellationToken token) =>
        ValueTask.FromException<MirrorPulseNamespaceTransferCopy>(new NotSupportedException("This runtime does not read original file transfers."));

    void NotifyNetworkRestored(InstanceId id) { }
    ValueTask WaitForReconnectJournalAsync(InstanceId id, CancellationToken token) => ValueTask.CompletedTask;
    IReadOnlyList<MirrorPulseNamespaceStartupRoot> NamespaceStartupResults => [];

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask RemoveDeploymentAsync(InstanceId id, Func<CancellationToken, Task> commit, CancellationToken token) =>
        ValueTask.FromException(new NotSupportedException("This runtime cannot check pending changes."));
    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask RefreshDeploymentRootAsync(RootRegistration root, CancellationToken token) =>
        ValueTask.FromException(new NotSupportedException("This runtime cannot activate deployment roots."));
    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceInitializationCompletion> RecoverNamespaceRootAsync(Guid operationId, RootId rootId,
        CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseNamespaceInitializationCompletion>(
            new NotSupportedException("This runtime does not recover selected namespace roots."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceInitializationCompletion> RecoverNamespaceCurrentTreeAsync(Guid operationId,
        CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseNamespaceInitializationCompletion>(
            new NotSupportedException("This runtime does not recover the current registered namespace graph."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceBornMemberRecoveryResult> RecoverNamespaceBornMemberAsync(Guid initializationOperationId, Guid actionId,
        Guid memberId, CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseNamespaceBornMemberRecoveryResult>(
            new NotSupportedException("This runtime does not execute registered born recovery."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceBirthProtection> VerifyNamespaceBornMemberRecoveryAsync(Guid initializationOperationId, Guid protectionId,
        Guid memberId, CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseNamespaceBirthProtection>(
            new NotSupportedException("This runtime does not verify registered born member recovery."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseProtectedNamespacePermissionResult> RecoverNamespaceOriginalMemberAsync(Guid initializationOperationId, Guid memberId,
        CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseProtectedNamespacePermissionResult>(
            new NotSupportedException("This runtime does not recover registered original members."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceInitializationCompletion> InitializeNamespaceProtectionAsync(Guid operationId,
        CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseNamespaceInitializationCompletion>(
            new NotSupportedException("This runtime does not initialize original namespace protection."));

    ValueTask<MirrorPulseNamespaceInitializationStatus> ReadNamespaceInitializationStatusAsync(Guid operationId,
        CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseNamespaceInitializationStatus>(
            new NotSupportedException("This runtime does not read initialization status."));
    ValueTask<IReadOnlyList<MirrorPulseNamespacePermissionTree>> ReadNamespacePermissionTreesAsync(RootId rootId,
        Guid? afterManifestId, int limit, CancellationToken cancellationToken) =>
        ValueTask.FromException<IReadOnlyList<MirrorPulseNamespacePermissionTree>>(new NotSupportedException("This runtime does not discover original permission captures."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespacePermissionTreeResult> RecoverNamespaceOriginalTreeAsync(Guid manifestId,
        CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseNamespacePermissionTreeResult>(
            new NotSupportedException("This runtime does not recover original permission trees."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceReplacementExecution> PrepareNamespaceReplacementAsync(Guid operationId, Guid memberId,
        string sourcePath, CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseNamespaceReplacementExecution>(
            new NotSupportedException("This Cloud Files runtime does not prepare controlled replacements."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceReplacementCompletion> ExecuteNamespaceReplacementAsync(Guid operationId,
        CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseNamespaceReplacementCompletion>(
            new NotSupportedException("This Cloud Files runtime does not execute controlled replacements."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceReplacementStatus> ReadNamespaceReplacementStatusAsync(Guid operationId,
        CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseNamespaceReplacementStatus>(
            new NotSupportedException("This Cloud Files runtime does not read replacement status."));
    MirrorPulseJournalPumpHealth? JournalHealth => null;
    IReadOnlyList<MirrorPulseManagedRootRenameRestoreResult> RootRenameRecoveryResults => [];
    ValueTask StartAsync(CancellationToken cancellationToken);

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceMemberRegistration> CreateNamespaceMemberAsync(Guid operationId, Guid parentMemberId,
        string name, bool isDirectory, CancellationToken cancellationToken) =>
        ValueTask.FromException<MirrorPulseNamespaceMemberRegistration>(
            new NotSupportedException("This Cloud Files runtime does not create controlled local members."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceBirthPlan> PrepareNamespaceImportAsync(Guid operationId, Guid parentMemberId,
        string name, string sourcePath, CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseNamespaceBirthPlan>(
            new NotSupportedException("This Cloud Files runtime does not prepare controlled imports."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceMemberRegistration> ExecuteNamespaceImportAsync(Guid operationId,
        CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseNamespaceMemberRegistration>(
            new NotSupportedException("This Cloud Files runtime does not execute controlled imports."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceImportStatus> ReadNamespaceImportStatusAsync(Guid operationId,
        CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseNamespaceImportStatus>(
            new NotSupportedException("This Cloud Files runtime does not read import status."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask ChangeFileAvailabilityAsync(string relativePath, bool pin, Action beginCommit, CancellationToken cancellationToken) =>
        ValueTask.FromException(new NotSupportedException("This runtime cannot change file availability."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseRemovalInventory> PreviewRemovalAsync(CancellationToken token) =>
        ValueTask.FromException<MirrorPulseRemovalInventory>(new NotSupportedException("Removal preview is unavailable."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceMemberInspection> InspectNamespaceMemberAsync(string relativePath,
        bool isDirectory, CancellationToken cancellationToken) =>
        ValueTask.FromException<MirrorPulseNamespaceMemberInspection>(
            new NotSupportedException("This Cloud Files runtime does not inspect namespace membership."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<IReadOnlyList<MirrorPulseNamespaceMemberTreeEntry>> ReadNamespaceMemberTreeAsync(Guid memberId,
        CancellationToken cancellationToken) => ValueTask.FromException<IReadOnlyList<MirrorPulseNamespaceMemberTreeEntry>>(
            new NotSupportedException("This Cloud Files runtime does not read namespace trees."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceMemberMoveIntent> PrepareNamespaceMemberMoveAsync(Guid operationId, Guid memberId,
        Guid targetParentMemberId, string targetName, CancellationToken cancellationToken) =>
        ValueTask.FromException<MirrorPulseNamespaceMemberMoveIntent>(
            new NotSupportedException("This Cloud Files runtime does not prepare controlled member moves."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceMemberMoveCompletion> ExecuteNamespaceMemberMoveAsync(
        Guid operationId, CancellationToken cancellationToken) =>
        ValueTask.FromException<MirrorPulseNamespaceMemberMoveCompletion>(
            new NotSupportedException("This Cloud Files runtime does not execute controlled member moves."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceMemberMoveStatus> ReadNamespaceMemberMoveStatusAsync(Guid operationId,
        CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseNamespaceMemberMoveStatus>(
            new NotSupportedException("This Cloud Files runtime does not read controlled move status."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceRetirement> PrepareNamespaceMemberRetirementAsync(Guid operationId, Guid memberId,
        CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseNamespaceRetirement>(
            new NotSupportedException("This Cloud Files runtime does not prepare controlled retirements."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceRetirement> ExecuteNamespaceMemberRetirementAsync(Guid operationId,
        CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseNamespaceRetirement>(
            new NotSupportedException("This Cloud Files runtime does not execute controlled retirements."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceRetirement> ReadNamespaceMemberRetirementAsync(Guid operationId,
        CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseNamespaceRetirement>(
            new NotSupportedException("This Cloud Files runtime does not read controlled retirement receipts."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceRetirementBatch> PrepareNamespaceRetirementBatchAsync(Guid operationId, Guid memberId,
        CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseNamespaceRetirementBatch>(
            new NotSupportedException("This Cloud Files runtime does not prepare subtree retirements."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceRetirementBatch> ExecuteNamespaceRetirementBatchAsync(Guid operationId,
        CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseNamespaceRetirementBatch>(
            new NotSupportedException("This Cloud Files runtime does not execute subtree retirements."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceRetirementBatch> ReadNamespaceRetirementBatchAsync(Guid operationId,
        CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseNamespaceRetirementBatch>(
            new NotSupportedException("This Cloud Files runtime does not read subtree retirement receipts."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseNamespaceBirthRecoveryResult> ExecuteNamespaceBirthRecoveryAsync(
        Guid recoveryId, CancellationToken cancellationToken) =>
        ValueTask.FromException<MirrorPulseNamespaceBirthRecoveryResult>(
            new NotSupportedException("This Cloud Files runtime does not execute staged birth recovery."));

    ValueTask<MirrorPulseManagedRootRenameRecovery> RecoverManagedRootRenameAsync(
        Guid operationId, CancellationToken cancellationToken) =>
        ValueTask.FromException<MirrorPulseManagedRootRenameRecovery>(
            new NotSupportedException("This Cloud Files runtime does not recover managed root renames."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseRootRenameHistory> PrepareManagedRootRenameAsync(RootId rootId, string label,
        CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseRootRenameHistory>(
            new NotSupportedException("This Cloud Files runtime does not prepare managed root renames."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseManagedRootRenameExecution> ExecuteManagedRootRenameAsync(Guid operationId,
        CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseManagedRootRenameExecution>(
            new NotSupportedException("This Cloud Files runtime does not execute protected root renames."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseManagedRootRenameCancellation> CancelManagedRootRenameAsync(Guid operationId,
        CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseManagedRootRenameCancellation>(
            new NotSupportedException("This Cloud Files runtime does not cancel unstarted protected root renames."));

    ValueTask<MirrorPulseCloudStatusSnapshot> ReadStatusAsync(
        IEnumerable<InstanceId> instanceIds,
        CancellationToken cancellationToken) =>
        ValueTask.FromException<MirrorPulseCloudStatusSnapshot>(
            new NotSupportedException("This Cloud Files runtime does not expose status."));

    ValueTask<ReadOnlyMemory<byte>?> ReadRemotePollCursorAsync(RootRegistration root, CancellationToken token) =>
        ValueTask.FromException<ReadOnlyMemory<byte>?>(new NotSupportedException("This runtime does not expose root polling cursors."));

    ValueTask<MirrorPulsePollRevision> CompareFileRevisionAsync(RootRegistration root, CloudPlaceholderIdentity identity, string path, long length, CancellationToken token) =>
        ValueTask.FromResult(MirrorPulsePollRevision.Unknown);

    ValueTask<IReadOnlySet<Guid>> ReadMaterializedRemoteItemsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken token) =>
        ValueTask.FromException<IReadOnlySet<Guid>>(new NotSupportedException("This runtime does not expose materialized remote items."));

    ValueTask<MirrorPulseRemoteBatchResult> ApplyRemoteBatchAsync(
        InstanceId instanceId,
        CloudRemoteChangeBatch batch,
        MirrorPulseProductCatalog catalog,
        MirrorPulseConflictCenter center,
        MirrorPulseConflictNotificationBridge notifications,
        CloudRemoteApplyOptions? options,
        CancellationToken cancellationToken) =>
        ValueTask.FromException<MirrorPulseRemoteBatchResult>(
            new NotSupportedException("This Cloud Files runtime does not apply remote batches."));

    ValueTask<MirrorPulseRemoteBatchResult> ApplyAdapterRemoteBatchAsync(InstanceId instanceId, AdapterRemoteChangeBatch batch,
        MirrorPulseProductCatalog catalog, MirrorPulseConflictCenter center, MirrorPulseConflictNotificationBridge notifications,
        CloudRemoteApplyOptions? options, CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseRemoteBatchResult>(
            new NotSupportedException("This Cloud Files runtime does not project incoming Adapter batches."));

    ValueTask<MirrorPulseRemoteBatchResult> ApplyAdmittedRemoteBatchAsync(InstanceId instanceId, CloudRemoteChangeBatch batch,
        MirrorPulseProductCatalog catalog, MirrorPulseConflictCenter center, MirrorPulseConflictNotificationBridge notifications,
        MirrorPulseNamespaceWorkAdmission.WorkLease admission, CloudRemoteApplyOptions? options, CancellationToken cancellationToken) =>
        ValueTask.FromException<MirrorPulseRemoteBatchResult>(new NotSupportedException("This runtime does not continue admitted remote polling."));

    [SupportedOSPlatform("windows10.0.26100")]
    ValueTask<MirrorPulseCoalescedConflictRemoteObservation?> RefreshConflictVersionAsync(Guid commandId, Guid conflictId,
        CancellationToken cancellationToken) => ValueTask.FromException<MirrorPulseCoalescedConflictRemoteObservation?>(
            new NotSupportedException("This Cloud Files runtime does not explicitly refresh conflict versions."));

    ValueTask<MirrorPulseConflictResolution> ApplyUploadConflictAsync(Guid conflictId,
        MirrorPulseConflictAction action, CancellationToken cancellationToken) =>
        ApplyUploadConflictAsync(conflictId, action, null, cancellationToken);

    ValueTask<MirrorPulseConflictResolution> ApplyUploadConflictAsync(
        Guid conflictId,
        MirrorPulseConflictAction action,
        ConflictRequestIntent? intent, CancellationToken cancellationToken) =>
        ValueTask.FromException<MirrorPulseConflictResolution>(
            new NotSupportedException("This Cloud Files runtime does not resolve upload conflicts."));

    ValueTask<UploadConflictEvidence> ReadUploadEvidenceAsync(MirrorPulseConflictRecord conflict,
        MirrorPulseJournalCoalescingPlan? group, CancellationToken token) =>
        ValueTask.FromResult(default(UploadConflictEvidence));

    ValueTask<(bool CanDismiss, bool CanApplyDelete, bool CanCopyRemote)> ReadRemoteChoicesAsync(MirrorPulseConflictRecord conflict,
        CancellationToken token) => ValueTask.FromResult((false, false, false));

    ValueTask<MirrorPulseRemoteConflictActionOutcome> ApplyRemoteConflictAsync(
        Guid conflictId,
        MirrorPulseConflictAction action,
        MirrorPulseProductCatalog catalog,
        ConflictRequestIntent? intent, CancellationToken cancellationToken) =>
        ValueTask.FromException<MirrorPulseRemoteConflictActionOutcome>(
            new NotSupportedException("This Cloud Files runtime does not resolve remote conflicts."));

    ValueTask<MirrorPulseRemoteDeleteResolution> RecoverRemoteDeleteResolutionAsync(Guid commandId, CancellationToken cancellationToken) =>
        ValueTask.FromException<MirrorPulseRemoteDeleteResolution>(new NotSupportedException("This runtime does not recover explicit remote deletions."));

    ValueTask<MirrorPulseNamespaceRemoteUpdate> RecoverRemoteUpdateAsync(Guid operationId, CancellationToken cancellationToken) =>
        ValueTask.FromException<MirrorPulseNamespaceRemoteUpdate>(new NotSupportedException("This runtime does not recover original remote updates."));
}

public interface IMirrorPulseCloudRuntimeFactory
{
    IMirrorPulseCloudRuntime Create(MirrorPulseStoragePaths paths);
}

[SupportedOSPlatform("windows10.0.16299")]
public sealed class CfSharpMirrorPulseCloudRuntimeFactory : IMirrorPulseCloudRuntimeFactory
{
    private readonly ICloudDemandProvider? _provider;
    private readonly IMirrorPulseWorkerUploadTransport? _uploads;
    private readonly IMirrorPulseWorkerStatTransport? _stats;
    private readonly IMirrorPulseWorkerMutationTransport? _mutations;
    private readonly MirrorPulseRootRouter? _router;
    private readonly MirrorPulseProductCatalog? _catalog;
    private readonly Func<InstanceId, bool>? _mayDispatch;
    private readonly MirrorPulseConflictCenter? _conflicts;
    private readonly MirrorPulseConflictNotificationBridge? _notifications;
    private readonly MirrorPulseInstanceScheduler? _scheduler;
    private readonly MirrorPulseNamespaceExecutionSession? _namespaceExecution;
    private readonly MirrorPulseNamespaceActor? _namespaceActor;
    private readonly MirrorPulseNamespaceWorkAdmission? _namespaceWork;
    private readonly bool _initializeNamespaceOnStart;
    private readonly MirrorPulseTransferWorkerServices? _transfers;
    internal Func<ICloudStateStoreFactory, ICloudStateStoreFactory>? StateStoreDecorator { get; init; }
    internal Func<MirrorPulseTransferPublicationCheckpoint, CancellationToken, ValueTask>? TransferPublicationCheckpoint { get; init; }
    internal Action<CloudPlaceholderCreationReceipt>? TransferCreationReceiptReady { get; init; }
    internal Func<MirrorPulseTransferSourceRetirementCheckpoint, CancellationToken, ValueTask>? TransferSourceRetirementCheckpoint { get; init; }
    internal Func<MirrorPulseTransferAcknowledgementCheckpoint, CancellationToken, ValueTask>? TransferAcknowledgementCheckpoint { get; init; }
    internal Func<MirrorPulseNamespaceRetirementCheckpoint, ValueTask>? ControlledRetirementCheckpoint { get; init; }
    internal Action<CloudLocalChangeFeed>? TransferJournalReady { get; init; }
    internal Action<CloudFileSystem, MirrorPulseCfSharpStateSession>? TransferJournalOwnerReady { get; init; }
    internal Action<MirrorPulseJournalUploadSource>? TransferJournalSourceReady { get; init; }

    public CfSharpMirrorPulseCloudRuntimeFactory(
        ICloudDemandProvider? provider = null,
        IMirrorPulseWorkerUploadTransport? uploads = null,
        IMirrorPulseWorkerStatTransport? stats = null,
        IMirrorPulseWorkerMutationTransport? mutations = null,
        MirrorPulseRootRouter? router = null,
        MirrorPulseProductCatalog? catalog = null,
        Func<InstanceId, bool>? mayDispatch = null,
        MirrorPulseConflictCenter? conflicts = null,
        MirrorPulseConflictNotificationBridge? notifications = null,
        MirrorPulseInstanceScheduler? scheduler = null,
        MirrorPulseNamespaceExecutionSession? namespaceExecution = null,
        MirrorPulseNamespaceActor? namespaceActor = null,
        MirrorPulseNamespaceWorkAdmission? namespaceWork = null,
        bool initializeNamespaceOnStart = false,
        MirrorPulseTransferWorkerServices? transfers = null)
    {
        _provider = provider;
        _uploads = uploads;
        _stats = stats;
        _mutations = mutations;
        _router = router;
        _catalog = catalog;
        _mayDispatch = mayDispatch;
        _conflicts = conflicts;
        _notifications = notifications;
        _scheduler = scheduler;
        _namespaceExecution = namespaceExecution;
        _namespaceActor = namespaceActor;
        _namespaceWork = namespaceWork;
        _initializeNamespaceOnStart = initializeNamespaceOnStart;
        _transfers = transfers;
        if (initializeNamespaceOnStart && (namespaceWork is null || catalog is null || router is null || namespaceExecution is null || namespaceActor is null))
            throw new ArgumentException("Automatic namespace startup requires the complete shared Host namespace boundary.");
    }

    public IMirrorPulseCloudRuntime Create(MirrorPulseStoragePaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var state = new MirrorPulseCfSharpStateSession(paths);
        var provider = _provider ?? MirrorPulseDemandProvider.CreateWithoutAdapters(paths.SyncRootPath);
        return new CfSharpRuntime(new MirrorPulseCloudFileSystemBuilder(paths)
            .WithStateStore(StateStoreDecorator?.Invoke(state) ?? state)
            .WithContentProvider(provider)
            .Build(), state, provider, StateStoreDecorator, paths.SyncRootPath, paths.DataRootPath, _uploads, _stats, _mutations, _router, _catalog,
            _mayDispatch, _conflicts, _notifications, _scheduler, _namespaceExecution, _namespaceActor, _namespaceWork, _initializeNamespaceOnStart, _transfers,
            TransferPublicationCheckpoint, TransferSourceRetirementCheckpoint, TransferAcknowledgementCheckpoint, TransferJournalReady, TransferJournalSourceReady,
            TransferCreationReceiptReady, ControlledRetirementCheckpoint, TransferJournalOwnerReady);
    }

    private sealed class CfSharpRuntime(
        CloudFileSystem fileSystem,
        MirrorPulseCfSharpStateSession state,
        ICloudDemandProvider provider,
        Func<ICloudStateStoreFactory, ICloudStateStoreFactory>? stateStoreDecorator,
        string syncRootPath,
        string dataRootPath,
        IMirrorPulseWorkerUploadTransport? uploads,
        IMirrorPulseWorkerStatTransport? stats,
        IMirrorPulseWorkerMutationTransport? mutations,
        MirrorPulseRootRouter? router,
        MirrorPulseProductCatalog? catalog,
        Func<InstanceId, bool>? mayDispatch,
        MirrorPulseConflictCenter? conflicts,
        MirrorPulseConflictNotificationBridge? notifications,
        MirrorPulseInstanceScheduler? scheduler,
        MirrorPulseNamespaceExecutionSession? namespaceExecution,
        MirrorPulseNamespaceActor? namespaceActor,
        MirrorPulseNamespaceWorkAdmission? namespaceWork,
        bool initializeNamespaceOnStart,
        MirrorPulseTransferWorkerServices? transfers,
        Func<MirrorPulseTransferPublicationCheckpoint, CancellationToken, ValueTask>? transferPublicationCheckpoint,
        Func<MirrorPulseTransferSourceRetirementCheckpoint, CancellationToken, ValueTask>? transferSourceRetirementCheckpoint,
        Func<MirrorPulseTransferAcknowledgementCheckpoint, CancellationToken, ValueTask>? transferAcknowledgementCheckpoint,
        Action<CloudLocalChangeFeed>? transferJournalReady,
        Action<MirrorPulseJournalUploadSource>? transferJournalSourceReady,
        Action<CloudPlaceholderCreationReceipt>? transferCreationReceiptReady,
        Func<MirrorPulseNamespaceRetirementCheckpoint, ValueTask>? controlledRetirementCheckpoint,
        Action<CloudFileSystem, MirrorPulseCfSharpStateSession>? transferJournalOwnerReady)
        : IMirrorPulseCloudRuntime, IRemovalPreparation, IRemovalRecovery
    {
        private MirrorPulseJournalUploadPump? _uploadPump;
        private CloudLocalChangeFeed? _transferJournal;
        private IMirrorPulseRetiredTransferObservationHandler? _retiredSourceObservations;
        private bool _ownsTransferJournal;
        private MirrorPulseRetainedRemoteBatchRecoveryPump? _retainedRecovery;
        private MirrorPulseUploadConflictActions? _conflictActions;
        private MirrorPulseConflictRemoteVersionRefresh? _remoteVersionRefresh;
        private MirrorPulseRemoteConflictActions? _remoteConflictActions;
        private MirrorPulseCloudProviderDiagnostics? _providerDiagnostics;
        private long _startupCheckpoint;
        private long _startupSequence;
        private readonly MirrorPulseInstanceScheduler _scheduler = scheduler ?? new();
        private readonly bool _ownsScheduler = scheduler is null;
        private readonly MirrorPulseNamespaceExecutionSession? _namespaceExecution = namespaceExecution;
        private readonly MirrorPulseNamespaceActor? _namespaceActor = namespaceActor;
        private readonly MirrorPulseNamespacePermissionCoordinator? _permissions = catalog is null ? null : new(catalog);
        private MirrorPulseNamespaceInitializationResult? _initializationProtection;
        private readonly SemaphoreSlim _initializationGate = new(1, 1);
        private readonly SemaphoreSlim _recoveryRequests = new(1, 1);
        private readonly CancellationTokenSource _admissionShutdown = new();
        private int _initializationClosing;
        private readonly object _disposal = new();
        private Task? _disposeTask;
        private MirrorPulseManagedRootRenameService? _rootRenames;
        private MirrorPulseNamespaceAnchorProtection? _scopedAnchorProtection;
        private MirrorPulseNamespaceAnchorProtection? _startupProtection;
        private CloudFileSystem? _startupProtectionOwner;
        private MirrorPulseRootLabelJournalRecovery? _rootLabelJournalRecovery;
        public IReadOnlyList<MirrorPulseNamespaceStartupRoot> NamespaceStartupResults { get; private set; } = [];
        public IReadOnlyList<MirrorPulseManagedRootRenameRestoreResult> RootRenameRecoveryResults { get; private set; } = [];
        public async ValueTask WaitForReconnectJournalAsync(InstanceId id, CancellationToken token)
        {
            if (_transferJournal is not { IsStarted: true } feed || router is null || _uploadPump is null) return;
            // Give the upload pump the first turn after reconnect. An immediate remote scan
            // can echo a newly uploaded file while its local attribute receipts are still pending.
            // Do not hold the instance scheduler or acknowledge anything on behalf of the pump.
            _uploadPump.NotifyNetworkRestored(id);
            await MirrorPulseReconnectJournal.WaitAsync(HasPendingAsync, token).ConfigureAwait(false);

            async ValueTask<bool> HasPendingAsync(CancellationToken current)
            {
                var scan = await feed.BeginScanAsync(current).ConfigureAwait(false);
                long after = 0;
                while (!scan.RequiresFullRescan)
                {
                    var page = await feed.ReadAfterMetadataValidationAsync(scan, after, 128, current).ConfigureAwait(false);
                    if (page.RequiresFullRescan) return true;
                    if (page.Changes.Any(change => Belongs(change.RelativePath) || Belongs(change.PreviousRelativePath))) return true;
                    if (!page.HasMore) return false;
                    if (page.LastScannedSequence <= after || page.LastScannedSequence > scan.ThroughSequence)
                        throw new InvalidDataException("Cannot verify the reconnect journal boundary.");
                    after = page.LastScannedSequence;
                }
                return true;
            }

            bool Belongs(string? path)
            {
                if (string.IsNullOrEmpty(path)) return false;
                try { return router.ResolvePath(path).InstanceId == id; }
                catch (FileNotFoundException) { return false; }
            }
        }

        public void NotifyNetworkRestored(InstanceId id) => _uploadPump?.NotifyNetworkRestored(id);
        public MirrorPulseJournalPumpHealth? JournalHealth => _retainedRecovery?.HasFailures is true
            ? new(false, 1, "RemoteBatchRecoveryFailed") : _uploadPump?.Health;

        [SupportedOSPlatform("windows10.0.26100")]
        private MirrorPulseNamespaceTransferCoordinator TransferCoordinator()
        {
            RequireImportBoundary();
            if (transfers is null) throw new NotSupportedException("Transfers require the Host's connected Worker boundary.");
            return new(fileSystem, state, catalog!, router!, _namespaceExecution!, _namespaceActor!,
                new MirrorPulseLocalTransferContentStore(new(syncRootPath, dataRootPath)), mayDispatch ?? (_ => false), transfers.ProtocolVersion)
            {
                TargetPublicationCheckpoint = transferPublicationCheckpoint,
                TargetCreationReceiptReady = transferCreationReceiptReady,
                SourceRetirementCheckpoint = transferSourceRetirementCheckpoint,
                AcknowledgementCheckpoint = transferAcknowledgementCheckpoint,
                JournalFeed = _transferJournal,
                RetiredSourceObservations = _retiredSourceObservations
            };
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask<bool> PrepareDirectoryNamespaceTransferAsync(Guid operationId, Guid memberId,
            Guid targetParentMemberId, string name, CancellationToken token)
        {
            RequireImportBoundary();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            var existing = await catalog!.ReadNamespaceDirectoryTransferAsync(operationId, token).ConfigureAwait(false);
            if (existing is not null)
            {
                if (existing.Command.SourceMemberId != memberId || existing.Command.TargetParentMemberId != targetParentMemberId ||
                    existing.Command.TargetName != name)
                    throw new InvalidOperationException("The original operation belongs to a different directory transfer request.");
                return true;
            }
            if (await catalog.ReadNamespaceTransferAsync(operationId, token).ConfigureAwait(false) is not null ||
                await catalog.ReadNamespaceMemberAsync(memberId, token).ConfigureAwait(false) is not { IsDirectory: true })
                return false;
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            if (name.Contains('/') || name.Contains('\\')) throw new ArgumentException("A transfer requires one direct child name.", nameof(name));
            if (namespaceWork is null || transfers is null)
                throw new NotSupportedException("Directory transfers require Host root admissions and Worker transports.");
            var source = await catalog.ReadNamespaceMemberProtectionSnapshotAsync(memberId, token).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The transfer source directory is not registered.");
            var target = await catalog.ReadNamespaceMemberProtectionSnapshotAsync(targetParentMemberId, token).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The transfer target parent is not registered.");
            if (!target.Context.Member.IsDirectory || source.Context.Member.RootId is not { } sourceRoot ||
                target.Context.Member.RootId is not { } targetRoot || sourceRoot == targetRoot)
                throw new InvalidOperationException("A directory transfer requires distinct managed source and target roots.");
            var coordinator = TransferCoordinator();
            using var admission = namespaceWork.Enter([sourceRoot, targetRoot]);
            await WithCurrentLibraryAsync(async stop =>
            {
                await coordinator.MaterializeDirectorySourceAsync(source, target, stop).ConfigureAwait(false);
                return true;
            }, token).ConfigureAwait(false);
            var instances = router!.Registrations.Where(root => root.RootId == sourceRoot || root.RootId == targetRoot)
                .Select(root => root.InstanceId).Distinct();
            _ = await WithAdmittedInstancesLibraryAsync(instances, (_, stop) =>
                coordinator.PrepareDirectoryAsync(operationId, source, target, name, transfers, stop), token).ConfigureAwait(false);
            return true;
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask<bool> ResumeDirectoryNamespaceTransferAsync(Guid operationId, CancellationToken token)
        {
            RequireImportBoundary();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            var plan = await catalog!.ReadNamespaceDirectoryTransferAsync(operationId, token).ConfigureAwait(false);
            if (plan is null) return false;
            if ((await catalog.ReadNamespaceDirectoryTransferAcknowledgementAsync(operationId, token).ConfigureAwait(false))?.AcknowledgedAt is not null)
                return true;
            if (namespaceWork is null || transfers is null || _retiredSourceObservations is null)
                throw new NotSupportedException("Directory transfer completion requires root admission and late journal recovery.");
            var coordinator = TransferCoordinator();
            RootId[] roots = [plan.SourceRoute.RootId, plan.TargetRoute.RootId];
            InstanceId[] instances = [plan.SourceRoute.InstanceId, plan.TargetRoute.InstanceId];
            await using var recovery = await namespaceWork.BeginRecoveryAsync(roots, token).ConfigureAwait(false);
            await WithAdmittedInstancesLibraryAsync(instances, async (instanceAdmission, stop) =>
            {
                var audit = new MirrorPulseNamespaceCurrentTreeRecoveryCoordinator(fileSystem, catalog, router!,
                    _namespaceExecution!, _namespaceActor!, instanceAdmission, _permissions!);
                bool recoverProtection = plan.SourceParent.Context.Protection.RoleSid != _namespaceExecution!.RoleSid.Value ||
                    plan.TargetParent.Context.Protection.RoleSid != _namespaceExecution.RoleSid.Value;
                var unprepared = recoverProtection
                    ? await coordinator.ReadUnpreparedDirectoryTargetAsync(operationId, stop).ConfigureAwait(false) : null;
                Guid? sourceRecovery = null, targetRecovery = null;
                if (recoverProtection)
                {
                    Guid? startedBirthId = unprepared?.Start.OperationId;
                    var completed = startedBirthId is { } birthId
                        ? await catalog.ReadDirectoryTransferStartRecoveryAuditIdsAsync(operationId, birthId, _namespaceExecution.RoleSid.Value, stop)
                            .ConfigureAwait(false)
                        : new Dictionary<RootId, Guid>();
                    var pending = roots.Any(root => !completed.ContainsKey(root))
                        ? await catalog.ReadPendingNamespaceInitializationsAsync(stop).ConfigureAwait(false) : [];
                    foreach (var root in roots)
                    {
                        if (!completed.TryGetValue(root, out Guid auditId))
                        {
                            var existing = pending.SingleOrDefault(status => status.Intent.DirectoryTransferOperationId == operationId &&
                                status.Intent.DirectoryTransferStartedBirthId == startedBirthId && status.Intent.Roots.Single().RootId == root);
                            await using var restored = await audit.RecoverDirectoryTransferRootAsync(existing?.Intent.OperationId ?? Guid.NewGuid(),
                                root, operationId, startedBirthId, stop).ConfigureAwait(false);
                            auditId = restored.Completion.OperationId;
                            var prior = _scopedAnchorProtection;
                            _scopedAnchorProtection = restored.TransferAnchor();
                            if (prior is not null) await prior.DisposeAsync().ConfigureAwait(false);
                        }
                        if (root == plan.TargetRoute.RootId) targetRecovery = auditId;
                        else sourceRecovery = auditId;
                    }
                }
                _ = await coordinator.CopyDirectoryAsync(operationId, transfers, stop, targetRecovery).ConfigureAwait(false);
                _ = await coordinator.VerifyDirectoryTargetAsync(operationId, transfers, stop, targetRecovery).ConfigureAwait(false);
                var activation = sourceRecovery is { } sourceAudit && targetRecovery is { } targetAudit
                    ? new MirrorPulseDirectoryTransferTargetActivation(sourceAudit, targetAudit, _namespaceExecution.RoleSid.Value)
                    : null;
                if (unprepared is { } started)
                    await coordinator.AdmitUnpreparedDirectoryTargetAsync(operationId, started.Ordinal, started.Start,
                        activation ?? throw new InvalidOperationException("Directory creation recovery requires both original root audits."), stop)
                        .ConfigureAwait(false);
                _ = await coordinator.DeleteDirectorySourceAsync(operationId, transfers, stop, targetRecovery, activation).ConfigureAwait(false);
                _ = await coordinator.RetireDirectorySourceAsync(operationId, transfers, stop).ConfigureAwait(false);
                _ = await coordinator.AcknowledgeDirectoryAsync(operationId, transfers, stop).ConfigureAwait(false);
                foreach (var root in roots)
                {
                    await using var restored = await audit.RecoverRootAsync(Guid.NewGuid(), root, stop).ConfigureAwait(false);
                    var prior = _scopedAnchorProtection;
                    _scopedAnchorProtection = restored.TransferAnchor();
                    if (prior is not null) await prior.DisposeAsync().ConfigureAwait(false);
                }
                recovery.CompleteAfterFreshAudit();
                return true;
            }, token).ConfigureAwait(false);
            return true;
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask<MirrorPulseNamespaceTransferCopy> PrepareNamespaceTransferAsync(Guid operationId, Guid memberId,
            Guid targetParentMemberId, string name, CancellationToken token)
        {
            RequireImportBoundary();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            if (operationId == Guid.Empty || memberId == Guid.Empty || targetParentMemberId == Guid.Empty)
                throw new ArgumentException("Original transfer and member identities are required.");
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            if (name.Contains('/') || name.Contains('\\')) throw new ArgumentException("A transfer requires one direct child name.", nameof(name));
            var historical = await catalog!.ReadNamespaceTransferAsync(operationId, token).ConfigureAwait(false);
            if (historical is not null)
            {
                if (historical.Plan.Source.Context.Member.MemberId != memberId ||
                    historical.Plan.TargetParent.Context.Member.MemberId != targetParentMemberId ||
                    historical.Plan.TargetRelativePath[(historical.Plan.TargetRelativePath.LastIndexOf('/') + 1)..] != name)
                    throw new InvalidOperationException("The original operation belongs to a different transfer request.");
                return historical;
            }
            var source = await catalog.ReadNamespaceMemberProtectionSnapshotAsync(memberId, token).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The transfer source member is not registered.");
            var target = await catalog.ReadNamespaceMemberProtectionSnapshotAsync(targetParentMemberId, token).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The transfer target parent is not registered.");
            if (source.Context.Member.IsDirectory || !target.Context.Member.IsDirectory ||
                source.Context.Member.RootId is not { } sourceRoot || target.Context.Member.RootId is not { } targetRoot || sourceRoot == targetRoot)
                throw new InvalidOperationException("A file transfer requires distinct managed source and target roots.");
            using var admission = namespaceWork?.Enter([sourceRoot, targetRoot]);
            await WithCurrentLibraryAsync(async stop =>
            {
                await TransferCoordinator().MaterializeSourceAsync(source, target, stop).ConfigureAwait(false); return true;
            }, token).ConfigureAwait(false);
            var instances = router!.Registrations.Where(root => root.RootId == sourceRoot || root.RootId == targetRoot)
                .Select(root => root.InstanceId).Distinct();
            return await WithAdmittedInstancesLibraryAsync(instances, (_, stop) =>
                TransferCoordinator().PrepareAsync(operationId, source, target, name, stop), token).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public ValueTask<MirrorPulseNamespaceTransferCopy> CopyNamespaceTransferAsync(Guid operationId, CancellationToken token) =>
            RunTransferAsync(operationId, verifyTarget: false, token);

        [SupportedOSPlatform("windows10.0.26100")]
        public ValueTask<MirrorPulseNamespaceTransferCopy> VerifyNamespaceTransferTargetAsync(Guid operationId, CancellationToken token) =>
            RunTransferAsync(operationId, verifyTarget: true, token);

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask<MirrorPulseNamespaceTransferCopy> PrepareNamespaceTransferTargetBirthAsync(Guid operationId, CancellationToken token)
        {
            RequireImportBoundary();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            var copy = await ReadNamespaceTransferAsync(operationId, token).ConfigureAwait(false);
            if (copy.TargetBirth is not null) return copy;
            await using var admission = namespaceWork is null ? null : await namespaceWork.EnterPendingOperationAsync(
                new[] { copy.Plan.SourceRoute.RootId, copy.Plan.TargetRoute.RootId }, token).ConfigureAwait(false);
            return await WithAdmittedInstancesLibraryAsync(new[] { copy.Plan.SourceRoute.InstanceId, copy.Plan.TargetRoute.InstanceId }.Distinct(),
                async (instanceAdmission, stop) =>
                {
                    var current = await ReadNamespaceTransferAsync(operationId, stop).ConfigureAwait(false);
                    if (current.TargetBirth is not null) return current;
                    var recovery = await RecoverFileTransferCopyRoleAsync(current, instanceAdmission, stop).ConfigureAwait(false);
                    return await TransferCoordinator().PrepareTargetBirthAsync(operationId, recovery, stop).ConfigureAwait(false);
                }, token).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask<MirrorPulseNamespaceTransferCopy> PublishNamespaceTransferTargetAsync(Guid operationId, CancellationToken token)
        {
            RequireImportBoundary();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            var copy = await ReadNamespaceTransferAsync(operationId, token).ConfigureAwait(false);
            if (copy.TargetPublication is not null) return copy;
            await using var admission = namespaceWork is null ? null : await namespaceWork.EnterPendingOperationAsync(
                new[] { copy.Plan.SourceRoute.RootId, copy.Plan.TargetRoute.RootId }, token).ConfigureAwait(false);
            return await WithAdmittedInstancesLibraryAsync(new[] { copy.Plan.SourceRoute.InstanceId, copy.Plan.TargetRoute.InstanceId }.Distinct(),
                async (instances, stop) =>
                {
                    var current = await ReadNamespaceTransferAsync(operationId, stop).ConfigureAwait(false);
                    if (current.TargetPublication is not null) return current;
                    var target = current.TargetBirth ?? throw new InvalidOperationException("The transfer target has no selected birth.");
                    MirrorPulseFileTransferRecovery? activation = null;
                    if (current.TargetRoleSid != _namespaceExecution!.RoleSid.Value)
                    {
                        if (await catalog!.ReadNamespaceBirthStartAsync(target.Birth.OperationId, stop).ConfigureAwait(false) is { } start)
                        {
                            var coordinator = TransferCoordinator();
                            await coordinator.RequireUnpreparedFileTargetAsync(current, start, stop).ConfigureAwait(false);
                            var recovery = await RequireFileTransferRoleAuditsAsync(current.Plan, instances, stop, start.OperationId).ConfigureAwait(false);
                            await coordinator.RequireUnpreparedFileTargetAsync(current, start, stop, recovery).ConfigureAwait(false);
                        }
                        else
                            activation = await RequireFileTransferRoleAuditsAsync(current.Plan, instances, stop).ConfigureAwait(false);
                    }
                    return await TransferCoordinator().PublishTargetAsync(operationId, activation, stop).ConfigureAwait(false);
                }, token).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask<MirrorPulseNamespaceTransferCopy> DeleteNamespaceTransferSourceAsync(Guid operationId, CancellationToken token)
        {
            RequireImportBoundary();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            var copy = await ReadNamespaceTransferAsync(operationId, token).ConfigureAwait(false);
            if (copy.Plan.SourceRemoteRevision is null)
                throw new InvalidOperationException("Conditional source deletion requires the original remote revision.");
            if (copy.SourceDeletion?.AcceptedAt is not null) return copy;
            if (copy.SourceDeletion is not null) throw new MirrorPulseMutationAmbiguousException("The original source delete needs its owned correlated acceptance before recovery.");
            await using var admission = namespaceWork is null ? null : await namespaceWork.EnterPendingOperationAsync(
                new[] { copy.Plan.SourceRoute.RootId, copy.Plan.TargetRoute.RootId }, token).ConfigureAwait(false);
            return await WithAdmittedInstancesLibraryAsync(new[] { copy.Plan.SourceRoute.InstanceId, copy.Plan.TargetRoute.InstanceId }.Distinct(),
                async (instances, stop) =>
                {
                    var current = await ReadNamespaceTransferAsync(operationId, stop).ConfigureAwait(false);
                    if (current.SourceDeletion?.AcceptedAt is not null) return current;
                    var recovery = await RecoverFileTransferRoleAsync(current, instances, afterPublication: true, stop).ConfigureAwait(false);
                    return await TransferCoordinator().DeleteSourceAsync(operationId, transfers!, recovery, stop).ConfigureAwait(false);
                }, token).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask<MirrorPulseNamespaceRetirement> RetireNamespaceTransferSourceAsync(Guid operationId, CancellationToken token)
        {
            RequireImportBoundary();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            var copy = await ReadNamespaceTransferAsync(operationId, token).ConfigureAwait(false);
            var retained = await catalog!.ReadNamespaceRetirementAsync(copy.Plan.DeleteOperationId, token).ConfigureAwait(false);
            if (retained?.Phase == MirrorPulseNamespaceRetirementPhase.Completed) return retained;
            await using var admission = namespaceWork is null ? null : await namespaceWork.EnterPendingOperationAsync(
                new[] { copy.Plan.SourceRoute.RootId, copy.Plan.TargetRoute.RootId }, token).ConfigureAwait(false);
            return await WithAdmittedInstancesLibraryAsync(new[] { copy.Plan.SourceRoute.InstanceId, copy.Plan.TargetRoute.InstanceId }.Distinct(),
                async (instances, stop) =>
                {
                    var current = await ReadNamespaceTransferAsync(operationId, stop).ConfigureAwait(false);
                    var activeRetirement = await catalog.ReadNamespaceRetirementAsync(current.Plan.DeleteOperationId, stop).ConfigureAwait(false);
                    if (activeRetirement?.Phase == MirrorPulseNamespaceRetirementPhase.Completed) return activeRetirement;
                    if (activeRetirement?.StartedAt is not null && activeRetirement.Intent.RoleSid != _namespaceExecution!.RoleSid.Value &&
                        !(await fileSystem.GetFile(current.Plan.Source.Context.Location.RelativePath).InspectAsync(stop).ConfigureAwait(false)).Exists)
                    {
                        var targetRoot = current.Plan.TargetRoute.RootId;
                        var audits = await RecoverFileTransferRootAuditsAsync(current.Plan.OperationId, [targetRoot], instances, stop).ConfigureAwait(false);
                        return await TransferCoordinator().RecoverMissingRetiredSourceAsync(operationId, audits[targetRoot], transfers!, stop)
                            .ConfigureAwait(false);
                    }
                    var recovery = await RecoverFileTransferRoleAsync(current, instances, afterPublication: true, stop).ConfigureAwait(false);
                    return await TransferCoordinator().RetireSourceAsync(operationId, transfers!, recovery, stop).ConfigureAwait(false);
                }, token).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask<MirrorPulseNamespaceTransferCopy> CompleteNamespaceTransferAsync(Guid operationId, CancellationToken token)
        {
            RequireImportBoundary();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            var copy = await ReadNamespaceTransferAsync(operationId, token).ConfigureAwait(false);
            // Completed history is readable without granting readiness to this Host from an old audit.
            if (copy.Acknowledgement?.AcknowledgedAt is not null) return copy;
            if (namespaceWork is null || _retiredSourceObservations is null)
                throw new NotSupportedException("Transfer completion requires Host root admissions and late-observation protection.");
            var roots = new[] { copy.Plan.SourceRoute.RootId, copy.Plan.TargetRoute.RootId };
            await using var recovery = await namespaceWork.BeginRecoveryAsync(roots, token).ConfigureAwait(false);
            return await WithAdmittedInstancesLibraryAsync(new[] { copy.Plan.SourceRoute.InstanceId, copy.Plan.TargetRoute.InstanceId }.Distinct(),
                async (instances, stop) =>
                {
                    var current = await ReadNamespaceTransferAsync(operationId, stop).ConfigureAwait(false);
                    var retirement = await catalog!.ReadNamespaceRetirementAsync(current.Plan.DeleteOperationId, stop).ConfigureAwait(false);
                    if (retirement?.Phase != MirrorPulseNamespaceRetirementPhase.Completed)
                        throw new InvalidOperationException("File transfer acknowledgement requires the original completed source retirement.");
                    var roleRecovery = retirement.Intent.RoleSid != _namespaceExecution!.RoleSid.Value && current.Acknowledgement?.AcknowledgedAt is null
                        ? await RecoverFileTransferRoleAsync(current, instances, afterPublication: true, stop).ConfigureAwait(false) : null;
                    var completed = await TransferCoordinator().AcknowledgeAsync(operationId, transfers!, roleRecovery, stop).ConfigureAwait(false);
                    // A later ordinary create/truncate write can leave the same protected
                    // target as a local file. Its completed copy/ACK is historical evidence,
                    // not current namespace admission. Restore the current registered graph
                    // through durable recovery actions before each independent fresh audit.
                    // Reuse the already admitted instance lease to avoid reacquiring it.
                    var coordinator = new MirrorPulseNamespaceCurrentTreeRecoveryCoordinator(fileSystem, catalog!, router!,
                        _namespaceExecution!, _namespaceActor!, instances, _permissions!);
                    foreach (var root in roots)
                    {
                        await using var restored = await coordinator.RecoverRootAsync(Guid.NewGuid(), root, stop).ConfigureAwait(false);
                        var prior = _scopedAnchorProtection; _scopedAnchorProtection = restored.TransferAnchor();
                        if (prior is not null) await prior.DisposeAsync().ConfigureAwait(false);
                    }
                    recovery.CompleteAfterFreshAudit();
                    return completed;
                }, token).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        private async ValueTask<MirrorPulseNamespaceTransferCopy> RunTransferAsync(Guid operationId, bool verifyTarget, CancellationToken token)
        {
            RequireImportBoundary();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            var copy = await ReadNamespaceTransferAsync(operationId, token).ConfigureAwait(false);
            if (verifyTarget ? copy.TargetVerification is not null : copy.CopyAcceptedAt is not null) return copy;
            if (transfers is null) throw new NotSupportedException("Transfers require connected normal-user Worker transports.");
            await using var admission = namespaceWork is null ? null : await namespaceWork.EnterPendingOperationAsync(
                new[] { copy.Plan.SourceRoute.RootId, copy.Plan.TargetRoute.RootId }, token).ConfigureAwait(false);
            return await WithAdmittedInstancesLibraryAsync(new[] { copy.Plan.SourceRoute.InstanceId, copy.Plan.TargetRoute.InstanceId }.Distinct(),
                async (instanceAdmission, stop) =>
                {
                    var current = await ReadNamespaceTransferAsync(operationId, stop).ConfigureAwait(false);
                    if (verifyTarget ? current.TargetVerification is not null : current.CopyAcceptedAt is not null) return current;
                    var recovery = await RecoverFileTransferCopyRoleAsync(current, instanceAdmission, stop).ConfigureAwait(false);
                    var coordinator = TransferCoordinator();
                    return verifyTarget
                        ? await coordinator.VerifyTargetAsync(operationId, transfers.Stats, transfers.Ranges, transfers.Directories, recovery, stop).ConfigureAwait(false)
                        : await coordinator.CopyAsync(operationId, transfers, recovery, stop).ConfigureAwait(false);
                }, token).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        private ValueTask<MirrorPulseFileTransferRecovery?> RecoverFileTransferCopyRoleAsync(MirrorPulseNamespaceTransferCopy copy,
            IMirrorPulseInstanceScheduler instanceAdmission, CancellationToken token) =>
            RecoverFileTransferRoleAsync(copy, instanceAdmission, afterPublication: false, token);

        [SupportedOSPlatform("windows10.0.26100")]
        private async ValueTask<MirrorPulseFileTransferRecovery?> RecoverFileTransferRoleAsync(MirrorPulseNamespaceTransferCopy copy,
            IMirrorPulseInstanceScheduler instanceAdmission, bool afterPublication, CancellationToken token)
        {
            var plan = copy.Plan;
            string role = _namespaceExecution!.RoleSid.Value;
            if (afterPublication)
            {
                if (copy.TargetPublication is null || copy.TargetBirth is null)
                    throw new InvalidOperationException("Source deletion requires its original published target.");
                if (copy.SourceDeletion is { AcceptedAt: null })
                    throw new MirrorPulseMutationAmbiguousException("The original source deletion has no durable acceptance receipt.");
                if (copy.TargetRoleSid == role) return null;
            }
            else if (plan.Source.Context.Protection.RoleSid == role && plan.SourceParent.Context.Protection.RoleSid == role &&
                plan.TargetParent.Context.Protection.RoleSid == role)
                return null;
            if (copy.CopyStartedAt is not null && copy.CopyAcceptedAt is null && !copy.CopyUsesWorkerPreparation)
                throw new MirrorPulseMutationAmbiguousException("The original transfer copy has no durable acceptance receipt.");
            if (namespaceWork is null || !afterPublication && copy.TargetBirthOperationId is not null)
                throw new InvalidOperationException("File transfer role recovery requires its fenced original transfer at a recoverable stage.");

            return await RequireFileTransferRoleAuditsAsync(plan, instanceAdmission, token).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        private async ValueTask<MirrorPulseFileTransferRecovery> RequireFileTransferRoleAuditsAsync(MirrorPulseNamespaceTransferPlan plan,
            IMirrorPulseInstanceScheduler instanceAdmission, CancellationToken token, Guid? startedBirthId = null)
        {
            if (namespaceWork is null) throw new InvalidOperationException("File transfer role recovery requires its two fenced roots.");
            var ids = await RecoverFileTransferRootAuditsAsync(plan.OperationId, [plan.SourceRoute.RootId, plan.TargetRoute.RootId],
                instanceAdmission, token, startedBirthId).ConfigureAwait(false);
            if (!ids.TryGetValue(plan.SourceRoute.RootId, out Guid sourceAudit) || !ids.TryGetValue(plan.TargetRoute.RootId, out Guid targetAudit))
                throw new InvalidDataException("File transfer recovery requires both original root audits.");
            return new(sourceAudit, targetAudit, _namespaceExecution!.RoleSid.Value);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        private async ValueTask<Dictionary<RootId, Guid>> RecoverFileTransferRootAuditsAsync(Guid operationId,
            IReadOnlyList<RootId> roots, IMirrorPulseInstanceScheduler instanceAdmission, CancellationToken token, Guid? startedBirthId = null)
        {
            var ids = await catalog!.ReadFileTransferRecoveryAuditIdsAsync(operationId, _namespaceExecution!.RoleSid.Value, token, startedBirthId)
                .ConfigureAwait(false);
            if (roots.Any(root => !ids.ContainsKey(root)))
            {
                var pending = await catalog.ReadPendingNamespaceInitializationsAsync(token).ConfigureAwait(false);
                var audit = new MirrorPulseNamespaceCurrentTreeRecoveryCoordinator(fileSystem, catalog, router!,
                    _namespaceExecution, _namespaceActor!, instanceAdmission, _permissions!);
                foreach (var root in roots)
                {
                    if (ids.ContainsKey(root)) continue;
                    var retained = pending.SingleOrDefault(status => status.Intent.FileTransferOperationId == operationId &&
                        status.Intent.FileTransferStartedBirthId == startedBirthId &&
                        status.Intent.Roots.Single().RootId == root);
                    await using var restored = await audit.RecoverFileTransferRootAsync(retained?.Intent.OperationId ?? Guid.NewGuid(),
                        root, operationId, startedBirthId, token).ConfigureAwait(false);
                    ids.Add(root, restored.Completion.OperationId);
                    var prior = _scopedAnchorProtection;
                    _scopedAnchorProtection = restored.TransferAnchor();
                    if (prior is not null) await prior.DisposeAsync().ConfigureAwait(false);
                }
            }
            return ids;
        }

        public async ValueTask<MirrorPulseNamespaceTransferCopy> ReadNamespaceTransferAsync(Guid operationId, CancellationToken token) =>
            catalog is null ? throw new NotSupportedException("Transfer status requires the Host catalog.") :
                await catalog.ReadNamespaceTransferAsync(operationId, token).ConfigureAwait(false)
                    ?? throw new FileNotFoundException("The original transfer is not registered.");

        [SupportedOSPlatform("windows10.0.26100")]
        public ValueTask<MirrorPulseNamespaceInitializationCompletion> RecoverNamespaceCurrentTreeAsync(Guid operationId,
            CancellationToken cancellationToken) => RecoverNamespaceCurrentTreeCoreAsync(operationId, null, cancellationToken);

        [SupportedOSPlatform("windows10.0.26100")]
        public ValueTask<MirrorPulseNamespaceInitializationCompletion> RecoverNamespaceRootAsync(Guid operationId, RootId rootId,
            CancellationToken cancellationToken) => RecoverNamespaceCurrentTreeCoreAsync(operationId, rootId, cancellationToken);

        [SupportedOSPlatform("windows10.0.26100")]
        private async ValueTask<MirrorPulseNamespaceInitializationCompletion> RecoverNamespaceCurrentTreeCoreAsync(Guid operationId,
            RootId? selectedRoot, CancellationToken cancellationToken)
        {
            if (operationId == Guid.Empty || selectedRoot?.Value == Guid.Empty)
                throw new ArgumentException("Current recovery requires a nonempty operation and selected root identity.");
            RequireImportBoundary();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            return await RunNamespaceInitializationRecoveryAsync(operationId, MirrorPulseNamespaceInitializationInventoryKind.CurrentInventory,
                selectedRoot, async (admission, instances, token) =>
            {
                if (selectedRoot is not null && _scopedAnchorProtection is null &&
                    await catalog!.ReadNamespaceInitializationCompletionAsync(operationId, token).ConfigureAwait(false) is null)
                    _scopedAnchorProtection = await new MirrorPulseNamespaceAnchorProtectionCoordinator(fileSystem, catalog, router!,
                        _namespaceExecution!, _namespaceActor!, _permissions!).ProtectAsync(token).ConfigureAwait(false);
                var coordinator = new MirrorPulseNamespaceCurrentTreeRecoveryCoordinator(fileSystem, catalog!, router!, _namespaceExecution!,
                    _namespaceActor!, instances, _permissions!);
                var result = selectedRoot is { } root
                    ? await coordinator.RecoverRootAsync(operationId, root, token).ConfigureAwait(false)
                    : await coordinator.RecoverAsync(operationId, token).ConfigureAwait(false);
                if (!result.IsHistoricalReplay)
                {
                    var prior = _initializationProtection; _initializationProtection = result;
                    if (prior is not null) await prior.DisposeAsync().ConfigureAwait(false);
                    admission?.CompleteAfterFreshAudit();
                }
                return result.Completion;
            }, cancellationToken).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask<MirrorPulseNamespaceInitializationCompletion> InitializeNamespaceProtectionAsync(Guid operationId,
            CancellationToken cancellationToken)
        {
            RequireImportBoundary();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            return await RunNamespaceInitializationRecoveryAsync(operationId, MirrorPulseNamespaceInitializationInventoryKind.OriginalInventory,
                null, async (admission, instances, token) =>
            {
                var result = await new MirrorPulseNamespaceInitializationCoordinator(fileSystem, catalog!, router!, _namespaceExecution!,
                    _namespaceActor!, instances, _permissions!).InitializeAsync(operationId, token).ConfigureAwait(false);
                if (!result.IsHistoricalReplay)
                {
                    var prior = _initializationProtection; _initializationProtection = result;
                    if (prior is not null) await prior.DisposeAsync().ConfigureAwait(false);
                    admission?.CompleteAfterFreshAudit();
                }
                return result.Completion;
            }, cancellationToken).ConfigureAwait(false);
        }

        private sealed record InitializationWorkRecovery(MirrorPulseNamespaceInitializationIntent? Retained,
            IReadOnlyList<RootRegistration> Registrations, IReadOnlyList<MirrorPulseNamespaceInitializationRoot>? PlannedRoots);

        [SupportedOSPlatform("windows10.0.26100")]
        private async ValueTask<MirrorPulseNamespaceInitializationCompletion> RunNamespaceInitializationRecoveryAsync(Guid operationId,
            MirrorPulseNamespaceInitializationInventoryKind inventoryKind, RootId? selectedRoot,
            Func<MirrorPulseNamespaceWorkAdmission.RecoveryLease?, IMirrorPulseInstanceScheduler, CancellationToken,
                ValueTask<MirrorPulseNamespaceInitializationCompletion>> recover, CancellationToken token)
        {
            using var admissionToken = CancellationTokenSource.CreateLinkedTokenSource(token, _admissionShutdown.Token);
            return await MirrorPulseRuntimeInstanceDispatcher.RunRecoveryAsync(_recoveryRequests, _scheduler,
                router!.Registrations.Select(root => root.InstanceId).Distinct(),
                stop => WithCurrentLibraryAsync(current => PrepareInitializationWorkRecoveryAsync(operationId, inventoryKind, current, selectedRoot), stop),
                (preparation, admission, instances, stop) => WithCurrentLibraryAsync(async current =>
                {
                    if (admission is not null)
                        await FinishInitializationWorkRecoveryAsync(operationId, inventoryKind, selectedRoot, preparation, instances, current).ConfigureAwait(false);
                    return await recover(admission, instances, current).ConfigureAwait(false);
                }, stop), admissionToken.Token).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        private async ValueTask<(InitializationWorkRecovery Preparation, Task<MirrorPulseNamespaceWorkAdmission.RecoveryLease?> Drain)>
            PrepareInitializationWorkRecoveryAsync(Guid operationId,
            MirrorPulseNamespaceInitializationInventoryKind inventoryKind, CancellationToken token, RootId? selectedRoot = null)
        {
            var retained = await catalog!.ReadNamespaceInitializationAsync(operationId, token).ConfigureAwait(false);
            if (retained?.RequestedInventoryKind is { } requested && requested != inventoryKind)
                throw new InvalidOperationException("The retained initialization requires its originally selected recovery route.");
            if (retained is not null && (selectedRoot is { } selected ? retained.Version != 4 || retained.Roots.Count != 1 ||
                retained.Roots[0].RootId != selected : retained.Version == 4))
                throw new InvalidOperationException("The retained initializer requires its explicit complete or selected-root recovery route.");
            var registrations = router!.Registrations.Where(root => selectedRoot is null || root.RootId == selectedRoot.Value)
                .OrderBy(root => root.RootId.Value).ToArray();
            if (namespaceWork is null || await catalog!.ReadNamespaceInitializationCompletionAsync(operationId, token).ConfigureAwait(false) is not null)
                return (new(retained, registrations, null), Task.FromResult<MirrorPulseNamespaceWorkAdmission.RecoveryLease?>(null));
            if (selectedRoot is not null && registrations.Length != 1)
                throw new InvalidOperationException("The selected recovery root is not configured.");
            if (retained is not null && !retained.Roots.Select(root => root.RootId).ToHashSet().SetEquals(registrations.Select(root => root.RootId)))
                throw new InvalidDataException("The initialization root layout changed after admission.");
            IReadOnlyList<MirrorPulseNamespaceInitializationRoot>? plannedRoots = null;
            if (retained is null)
            {
                plannedRoots = inventoryKind == MirrorPulseNamespaceInitializationInventoryKind.CurrentInventory
                    ? await MirrorPulseNamespaceCurrentRootSelector.SelectAsync(fileSystem, catalog, registrations, token).ConfigureAwait(false)
                    : await MirrorPulseNamespaceInitializationCoordinator.SelectOriginalRootsAsync(catalog, registrations, false, token).ConfigureAwait(false);
                if (inventoryKind == MirrorPulseNamespaceInitializationInventoryKind.OriginalInventory)
                    await MirrorPulseNamespaceInitializationCoordinator.RequireOriginalGraphAsync(catalog, registrations, plannedRoots, token).ConfigureAwait(false);
            }
            // Calling BeginRecovery closes the selected roots synchronously. Its asynchronous
            // tail is awaited only after releasing the library needed by accepted work.
            static async Task<MirrorPulseNamespaceWorkAdmission.RecoveryLease?> DrainAsync(Task<MirrorPulseNamespaceWorkAdmission.RecoveryLease> drain) =>
                await drain.ConfigureAwait(false);
            return (new(retained, registrations, plannedRoots), DrainAsync(namespaceWork.BeginRecoveryAsync(
                registrations.Select(root => root.RootId), token).AsTask()));
        }

        [SupportedOSPlatform("windows10.0.26100")]
        private async Task FinishInitializationWorkRecoveryAsync(Guid operationId,
            MirrorPulseNamespaceInitializationInventoryKind inventoryKind, RootId? selectedRoot, InitializationWorkRecovery preparation,
            IMirrorPulseInstanceScheduler instances, CancellationToken token)
        {
            if (preparation.Retained is null)
            {
                var selectedRoots = preparation.PlannedRoots ?? throw new InvalidDataException("The initializer has no selected root provenance.");
                if (inventoryKind == MirrorPulseNamespaceInitializationInventoryKind.OriginalInventory)
                    await MirrorPulseNamespaceInitializationCoordinator.RequireOriginalGraphAsync(catalog!, preparation.Registrations, selectedRoots, token).ConfigureAwait(false);
                else if (!selectedRoots.SequenceEqual(await MirrorPulseNamespaceCurrentRootSelector.SelectAsync(fileSystem, catalog!, preparation.Registrations, token).ConfigureAwait(false)))
                    throw new InvalidDataException("Current root provenance changed while earlier work drained.");
                await catalog!.PrepareNamespaceInitializationAsync(new(selectedRoot is not null ? 4 : selectedRoots.Count == 0 ? 3 : selectedRoots.Any(root => root.BornRootMemberId is not null) ? 2 : 1,
                    operationId, selectedRoots, DateTimeOffset.UtcNow)
                { RequestedInventoryKind = inventoryKind }, token).ConfigureAwait(false);
            }
            await ReopenLibraryForNamespaceRecoveryAsync(instances, token).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        private async Task ReopenLibraryForNamespaceRecoveryAsync(IMirrorPulseInstanceScheduler instances, CancellationToken token)
        {
            // Application leases do not cover the native transfer and official projection
            // after FetchChildren returns. Public disposal drains that complete library tail.
            await StopJournalServicesAsync().ConfigureAwait(false);
            _conflictActions = null; _remoteConflictActions = null; _rootRenames = null;
            await fileSystem.DisposeAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var paths = new MirrorPulseStoragePaths(syncRootPath, dataRootPath);
            state = new(paths);
            fileSystem = new MirrorPulseCloudFileSystemBuilder(paths).WithStateStore(stateStoreDecorator?.Invoke(state) ?? state)
                .WithContentProvider(provider).Build();
            await StartLibraryAsync(token).ConfigureAwait(false);
            await RefreshStartupAnchorForCurrentLibraryAsync(token).ConfigureAwait(false);
            await StartLibraryServicesAsync(token, instances).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        private async Task RefreshStartupAnchorForCurrentLibraryAsync(CancellationToken token)
        {
            if (_startupProtection is not { } prior) return;
            if (catalog is null || router is null || _namespaceExecution is null || _namespaceActor is null || _permissions is null)
                throw new InvalidOperationException("The protected startup anchor lost its Host ownership boundary.");
            var current = await new MirrorPulseNamespaceAnchorProtectionCoordinator(fileSystem, catalog, router,
                _namespaceExecution, _namespaceActor, _permissions).ProtectAsync(token).ConfigureAwait(false);
            bool transferred = false;
            try
            {
                if (current.Original != prior.Original || current.Change.Intent.RoleSid != _namespaceExecution.RoleSid.Value ||
                    current.Result.Permission?.Outcome is not (MirrorPulseNamespacePermissionOutcome.Verified or MirrorPulseNamespacePermissionOutcome.AlreadyVerified) ||
                    current.Result.Receipt is not { Outcome: CloudProtectedLocalOperationOutcome.Completed, Drained: true })
                    throw new InvalidDataException("Library recovery must retain the original anchor and a fresh drained protection check under this Host role.");
                // The old native handles still protect the anchor until the new owner's
                // actual guard has been verified. No tree admission or ACK is granted.
                _startupProtection = current; _startupProtectionOwner = fileSystem; transferred = true;
                var scoped = _scopedAnchorProtection; _scopedAnchorProtection = null;
                var initialized = _initializationProtection; _initializationProtection = null;
                try { if (scoped is not null) await scoped.DisposeAsync().ConfigureAwait(false); }
                finally
                {
                    try { if (initialized is not null) await initialized.DisposeAsync().ConfigureAwait(false); }
                    finally { await prior.DisposeAsync().ConfigureAwait(false); }
                }
            }
            finally { if (!transferred) await current.DisposeAsync().ConfigureAwait(false); }
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask RemoveDeploymentAsync(InstanceId id, Func<CancellationToken, Task> commit, CancellationToken token)
        {
            if (router is null || namespaceWork is null || _transferJournal is not { IsStarted: true } feed)
                throw new DeploymentRemovalException(DeploymentRemovalBlock.JournalUnavailable);
            var roots = router.Registrations.Where(root => root.InstanceId == id).ToArray();
            if (roots.Length != 1 || roots[0].State != RootRegistrationState.Disabled || roots[0].IsRetired)
                throw new DeploymentRemovalException(DeploymentRemovalBlock.NotPaused);
            await using var drain = await namespaceWork.WaitForRecoveryAsync([roots[0].RootId], token).ConfigureAwait(false);
            await WithAdmittedInstanceLibraryAsync(id, async (_, current) =>
            {
                // Inspect the complete public boundary, including both sides of a move.
                // Never acknowledge an observation on behalf of a departing deployment.
                var scan = await feed.BeginScanAsync(current).ConfigureAwait(false);
                long after = 0;
                while (true)
                {
                    if (scan.RequiresFullRescan) throw new DeploymentRemovalException(DeploymentRemovalBlock.Reconciliation);
                    var page = await feed.ReadAfterMetadataValidationAsync(scan, after, 128, current).ConfigureAwait(false);
                    if (page.RequiresFullRescan || page.Changes.Any(change =>
                        BelongsToDeployment(change.RelativePath) || BelongsToDeployment(change.PreviousRelativePath)))
                        throw new DeploymentRemovalException(DeploymentRemovalBlock.LocalChanges);
                    if (!page.HasMore) break;
                    if (page.LastScannedSequence <= after || page.LastScannedSequence > scan.ThroughSequence)
                        throw new InvalidDataException("Cannot verify pending deployment changes.");
                    after = page.LastScannedSequence;
                }
                await commit(current).ConfigureAwait(false);
                return true;
            }, token).ConfigureAwait(false);

            bool BelongsToDeployment(string? path)
            {
                if (string.IsNullOrEmpty(path)) return false;
                try { return router.ResolvePath(path).InstanceId == id; }
                catch (FileNotFoundException) { return false; }
            }
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask RefreshDeploymentRootAsync(RootRegistration root, CancellationToken token)
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) || namespaceWork is null || router is null ||
                catalog is null || _namespaceExecution is null || _namespaceActor is null || _permissions is null)
                throw new NotSupportedException("A live deployment requires protected namespace admission.");
            namespaceWork.Register(root.RootId);
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, _admissionShutdown.Token);
            await using var drained = await namespaceWork.WaitForRecoveryAsync([root.RootId], lifetime.Token).ConfigureAwait(false);
            await WithAdmittedInstanceLibraryAsync(root.InstanceId, async (instances, current) =>
            {
                var anchor = RequireCurrentStartupAnchor();
                var topology = await catalog.ReadAdapterTopologyAsync(current).ConfigureAwait(false);
                if (topology.Roots.SingleOrDefault(item => item.RootId == root.RootId) != root)
                    throw new InvalidOperationException("The requested deployment root has changed.");
                bool added = router.FindRegistration(root.RootId) is null;
                if (added)
                {
                    router.ReplaceRegistrations(router.Registrations.Append(root),
                        await catalog.ReadManagedRootNamesAsync(current).ConfigureAwait(false));
                }
                else router.RefreshLocalCommandLifecycleRegistration(root);

                MirrorPulseNamespaceStartupRoot result;
                if (!added && root.State == RootRegistrationState.Disabled)
                {
                    // Stop ordinary work without adopting, deleting or changing any resident item.
                    result = NamespaceStartupResults.FirstOrDefault(item => item.RootId == root.RootId) is { } previous
                        ? previous with { Admitted = false } : new(root.RootId, null, false, null);
                }
                else
                {
                    var member = await catalog.ReadNamespaceMemberByBindingAsync(anchor.Original.LocalObject, current).ConfigureAwait(false)
                        ?? throw new InvalidDataException("The deployment lost its live sync-root anchor.");
                    if (!added && NamespaceStartupResults.Any(item => item.RootId == root.RootId && item.RecoveryCode is null) &&
                        (await catalog.ReadNamespacePendingOperationsAsync(root.RootId, current).ConfigureAwait(false)).Count == 0 &&
                        !(await catalog.ReadPendingNamespaceInitializationsAsync(current).ConfigureAwait(false))
                            .Any(item => item.Intent.Roots.Any(entry => entry.RootId == root.RootId)))
                    {
                        // The disabled tree still belongs to this Host's role. Reinspect the
                        // complete live inventory without resealing every permission tree.
                        try
                        {
                            var audit = await new MirrorPulseNamespaceCurrentTreeAuditCoordinator(fileSystem, catalog, router,
                                _namespaceExecution, _namespaceActor, _permissions)
                            {
                                // Resume may encounter ordinary files created while paused.
                                // Isolate them exactly as on startup, before readmission.
                                ReviewLooseFiles = root.State == RootRegistrationState.Active
                            }.AuditRootAsync(member.MemberId, anchor, root.RootId, current)
                                .ConfigureAwait(false);
                            if (audit.Inventory.FencedRoots.Count != 0 || _startupProtection != anchor ||
                                audit.RoleSid != _namespaceExecution.RoleSid.Value || router.FindRegistration(root.RootId) != root)
                                throw new InvalidOperationException("The deployment requires recovery before ordinary synchronization.");
                            drained.CompleteAfterFreshAudit();
                            result = new(root.RootId, null, true, null);
                        }
                        catch (InvalidDataException error) when (error.InnerException is MirrorPulseNamespaceMemberRegistrar.OrdinaryFileRecoveryRequired &&
                            root.State == RootRegistrationState.Active && _startupProtection == anchor && router.FindRegistration(root.RootId) == root)
                        {
                            // Keep the recovery lease. Startup rechecks the original binding, restores
                            // its identity under a protected scope and audits the entire root again.
                            result = await new MirrorPulseNamespaceStartupCoordinator(fileSystem, catalog, router, _namespaceExecution,
                                _namespaceActor, instances, _permissions, namespaceWork).ActivateAsync(root, member, drained, current).ConfigureAwait(false);
                            if (!result.Admitted) throw new InvalidOperationException("The deployment requires identity recovery.", error);
                        }
                    }
                    else
                    {
                        result = await new MirrorPulseNamespaceStartupCoordinator(fileSystem, catalog, router, _namespaceExecution,
                            _namespaceActor, instances, _permissions, namespaceWork).ActivateAsync(root, member, drained, current).ConfigureAwait(false);
                    }
                }
                NamespaceStartupResults = [.. NamespaceStartupResults.Where(item => item.RootId != root.RootId), result];
                return true;
            }, lifetime.Token).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        private MirrorPulseNamespaceAnchorProtection RequireCurrentStartupAnchor()
        {
            if (_startupProtection is not { } guard || !ReferenceEquals(_startupProtectionOwner, fileSystem))
                throw new InvalidOperationException("The current library requires its own verified startup anchor before namespace authority.");
            return guard;
        }

        private async ValueTask<T> WithCurrentLibraryAsync<T>(Func<CancellationToken, ValueTask<T>> operation, CancellationToken token)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            using var admissionToken = CancellationTokenSource.CreateLinkedTokenSource(token, _admissionShutdown.Token);
            await _initializationGate.WaitAsync(admissionToken.Token).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
                return await operation(token).ConfigureAwait(false);
            }
            finally { _initializationGate.Release(); }
        }

        private async ValueTask<T> WithInstanceLibraryAsync<T>(InstanceId instance, Func<CancellationToken, ValueTask<T>> operation,
            CancellationToken token)
        {
            using var admissionToken = CancellationTokenSource.CreateLinkedTokenSource(token, _admissionShutdown.Token);
            return await MirrorPulseRuntimeInstanceDispatcher.RunAsync(_scheduler, instance,
                WithCurrentLibraryAsync, operation, admissionToken.Token).ConfigureAwait(false);
        }

        private ValueTask<T> WithAdmittedInstanceLibraryAsync<T>(InstanceId instance,
            Func<IMirrorPulseInstanceScheduler, CancellationToken, ValueTask<T>> operation, CancellationToken token) =>
            WithAdmittedInstancesLibraryAsync([instance], operation, token);

        private async ValueTask<T> WithAdmittedInstancesLibraryAsync<T>(IEnumerable<InstanceId> instances,
            Func<IMirrorPulseInstanceScheduler, CancellationToken, ValueTask<T>> operation, CancellationToken token)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            using var admissionToken = CancellationTokenSource.CreateLinkedTokenSource(token, _admissionShutdown.Token);
            await using var admitted = await _scheduler.AcquireAsync(instances, admissionToken.Token).ConfigureAwait(false);
            return await WithCurrentLibraryAsync(current => operation(admitted, current), admissionToken.Token).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        private async ValueTask<T> WithMemberRecoveryLibraryAsync<T>(Guid memberId,
            Func<IMirrorPulseInstanceScheduler, CancellationToken, ValueTask<T>> operation, CancellationToken token)
        {
            RequireImportBoundary();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            var member = await catalog!.ReadNamespaceMemberAsync(memberId, token).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The recovery member is not registered.");
            var root = router!.Registrations.Single(candidate => candidate.RootId == member.RootId);
            return await WithAdmittedInstanceLibraryAsync(root.InstanceId, operation, token).ConfigureAwait(false);
        }

        public ValueTask<MirrorPulseNamespaceInitializationStatus> ReadNamespaceInitializationStatusAsync(Guid operationId,
            CancellationToken cancellationToken) => catalog is null ? ValueTask.FromException<MirrorPulseNamespaceInitializationStatus>(
                new NotSupportedException("Initialization status requires the Host catalog.")) :
                new(catalog.ReadNamespaceInitializationStatusAsync(operationId, cancellationToken));

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask<MirrorPulseProtectedNamespacePermissionResult> RecoverNamespaceOriginalMemberAsync(Guid initializationOperationId,
            Guid memberId, CancellationToken cancellationToken)
        {
            RequireImportBoundary();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            return await WithMemberRecoveryLibraryAsync(memberId, (instances, token) =>
                new MirrorPulseNamespaceOriginalMemberRecoveryCoordinator(fileSystem, catalog!, router!, _namespaceExecution!,
                    _namespaceActor!, instances, _permissions!).RecoverAsync(initializationOperationId, memberId, token), cancellationToken).ConfigureAwait(false);
        }

        public ValueTask<IReadOnlyList<MirrorPulseNamespacePermissionTree>> ReadNamespacePermissionTreesAsync(RootId rootId,
            Guid? afterManifestId, int limit, CancellationToken cancellationToken) =>
            catalog is null ? ValueTask.FromException<IReadOnlyList<MirrorPulseNamespacePermissionTree>>(
                new NotSupportedException("Original permission capture discovery requires the Host catalog.")) :
                new(catalog.ReadNamespacePermissionTreesAsync(rootId, afterManifestId, limit, cancellationToken));

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask<MirrorPulseNamespaceBornMemberRecoveryResult> RecoverNamespaceBornMemberAsync(Guid initializationOperationId,
            Guid actionId, Guid memberId, CancellationToken cancellationToken)
        {
            RequireImportBoundary();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            return await WithMemberRecoveryLibraryAsync(memberId, (instances, token) =>
                new MirrorPulseNamespaceBornMemberRecoveryCoordinator(fileSystem, catalog!, router!, _namespaceExecution!,
                    _namespaceActor!, instances, _permissions!).RecoverAsync(initializationOperationId, actionId, memberId, token), cancellationToken).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask<MirrorPulseNamespaceBirthProtection> VerifyNamespaceBornMemberRecoveryAsync(Guid initializationOperationId,
            Guid protectionId, Guid memberId, CancellationToken cancellationToken)
        {
            RequireImportBoundary();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            return await WithMemberRecoveryLibraryAsync(memberId, (instances, token) =>
                new MirrorPulseNamespaceBornMemberReadbackCoordinator(fileSystem, catalog!, router!, _namespaceExecution!,
                    _namespaceActor!, instances).VerifyAsync(initializationOperationId, protectionId, memberId, token), cancellationToken).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask<MirrorPulseNamespacePermissionTreeResult> RecoverNamespaceOriginalTreeAsync(Guid manifestId,
            CancellationToken cancellationToken)
        {
            RequireImportBoundary();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            var tree = await catalog!.ReadNamespacePermissionTreeAsync(manifestId, cancellationToken).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The original recovery tree is not registered.");
            var root = router!.Registrations.Single(candidate => candidate.RootId == tree.Definition.Anchor.Intent.RootId);
            return await WithAdmittedInstanceLibraryAsync(root.InstanceId, (instances, token) =>
                new MirrorPulseNamespaceOriginalTreeRecoveryCoordinator(fileSystem, catalog!, router!,
                    _namespaceExecution!, _namespaceActor!, instances, _permissions!).RecoverAsync(manifestId, token), cancellationToken).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public ValueTask<MirrorPulseNamespaceMemberRegistration> CreateNamespaceMemberAsync(Guid operationId,
            Guid parentMemberId, string name, bool isDirectory, CancellationToken cancellationToken) =>
            CreateNamespaceMemberCoreAsync(operationId, parentMemberId, name, isDirectory, cancellationToken);

        [SupportedOSPlatform("windows10.0.26100")]
        private async ValueTask<MirrorPulseNamespaceMemberRegistration> CreateNamespaceMemberCoreAsync(Guid operationId,
            Guid parentMemberId, string name, bool isDirectory, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            if (router is null || catalog is null || _namespaceExecution is null || _namespaceActor is null)
                throw new NotSupportedException("Controlled creation requires the Host namespace boundary.");
            var parent = await catalog.ReadNamespaceMemberAsync(parentMemberId, cancellationToken).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The creation parent is not registered.");
            if (parent.RootId is null) throw new InvalidOperationException("Creation requires an Adapter's managed root.");
            var registration = router.Registrations.Single(root => root.RootId == parent.RootId);
            using var admission = registration.State == RootRegistrationState.Disabled ? null : namespaceWork?.Enter([registration.RootId]);
            await using var disabledAdmission = registration.State == RootRegistrationState.Disabled
                ? await EnterDisabledLocalBirthAsync(registration, operationId, MirrorPulseNamespaceBirthOrigin.ControlledCreation,
                    cancellationToken).ConfigureAwait(false) : null;
            return await WithInstanceLibraryAsync(registration.InstanceId, token =>
                new MirrorPulseNamespaceCreationCoordinator(fileSystem, state, catalog, router, _namespaceExecution, _namespaceActor)
                    .CreateAsync(operationId, parentMemberId, name, isDirectory, token), cancellationToken).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public ValueTask<MirrorPulseNamespaceBirthPlan> PrepareNamespaceImportAsync(Guid operationId, Guid parentMemberId,
            string name, string sourcePath, CancellationToken cancellationToken) =>
            PrepareNamespaceImportCoreAsync(operationId, parentMemberId, name, sourcePath, cancellationToken);

        [SupportedOSPlatform("windows10.0.26100")]
        private async ValueTask<MirrorPulseNamespaceBirthPlan> PrepareNamespaceImportCoreAsync(Guid operationId, Guid parentMemberId,
            string name, string sourcePath, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            RequireImportBoundary();
            if (operationId == Guid.Empty || parentMemberId == Guid.Empty)
                throw new ArgumentException("Operation and parent member IDs are required.");
            var parent = await catalog!.ReadNamespaceMemberAsync(parentMemberId, cancellationToken).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The import parent is not registered.");
            var registration = router!.Registrations.Single(root => root.RootId == parent.RootId);
            using var admission = registration.State == RootRegistrationState.Disabled ? null : namespaceWork?.Enter([registration.RootId]);
            await using var disabledAdmission = registration.State == RootRegistrationState.Disabled
                ? await EnterDisabledLocalBirthAsync(registration, operationId, MirrorPulseNamespaceBirthOrigin.Import,
                    cancellationToken).ConfigureAwait(false) : null;
            var inputs = new MirrorPulseLocalImportStagingStore(new MirrorPulseStoragePaths(syncRootPath, dataRootPath));
            // A source may hydrate through this SDK owner. Retain it while capturing input,
            // then release that scope before waiting for the instance's execution admission.
            var content = await WithCurrentLibraryAsync(async token => await _namespaceExecution!.RunNormalUserOperationAsync(
                () => inputs.StageAsync(operationId, sourcePath, token)).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
            await using var input = await _namespaceExecution!.RunNormalUserOperationAsync(
                () => inputs.OpenLeaseAsync(operationId, content, cancellationToken)).ConfigureAwait(false);
            return await WithInstanceLibraryAsync(registration.InstanceId, token =>
                new MirrorPulseNamespaceCreationCoordinator(fileSystem, state, catalog, router, _namespaceExecution, _namespaceActor!)
                    .PrepareImportAsync(operationId, parentMemberId, name, input, token), cancellationToken).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        private ValueTask<MirrorPulseNamespaceWorkAdmission.RecoveryLease> EnterDisabledLocalBirthAsync(
            RootRegistration root, Guid operationId, MirrorPulseNamespaceBirthOrigin origin, CancellationToken requestCancellation)
        {
            if (origin is not (MirrorPulseNamespaceBirthOrigin.ControlledCreation or MirrorPulseNamespaceBirthOrigin.Import))
                throw new ArgumentException("Closed local birth admission requires its disabled root and explicit local origin.");
            return EnterDisabledLocalOperationAsync(root, async token =>
            {
                var original = await catalog!.ReadNamespaceBirthAsync(operationId, token).ConfigureAwait(false);
                if (original is not null && (original.RootId != root.RootId || original.Origin != origin))
                    throw new InvalidOperationException("The operation ID does not own this local birth in the disabled root.");
                return original is not null;
            }, requestCancellation);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        private ValueTask<MirrorPulseNamespaceWorkAdmission.RecoveryLease> EnterDisabledLocalMoveAsync(
            RootRegistration root, Guid operationId, CancellationToken requestCancellation) =>
            EnterDisabledLocalOperationAsync(root, async token =>
            {
                var original = await catalog!.ReadNamespaceMemberMoveAsync(operationId, token).ConfigureAwait(false);
                if (original is not null && (original.RootId != root.RootId || original.Version != 1 || original.RemoteEntry is not null))
                    throw new InvalidOperationException("The operation ID does not own a controlled member move in this disabled root.");
                return original is not null;
            }, requestCancellation);

        [SupportedOSPlatform("windows10.0.26100")]
        private ValueTask<MirrorPulseNamespaceWorkAdmission.RecoveryLease> EnterDisabledLocalRetirementAsync(
            RootRegistration root, Guid operationId, CancellationToken requestCancellation) =>
            EnterDisabledLocalOperationAsync(root, async token =>
            {
                var original = await catalog!.ReadNamespaceRetirementAsync(operationId, token).ConfigureAwait(false);
                if (original is not null && (original.Intent.RootId != root.RootId || original.Intent.Version != 1 ||
                    original.Intent.BatchOperationId is not null || original.Intent.RemoteEntry is not null || original.Intent.TransferEntry is not null))
                    throw new InvalidOperationException("The operation ID does not own a controlled member retirement in this disabled root.");
                return original is not null;
            }, requestCancellation);

        [SupportedOSPlatform("windows10.0.26100")]
        private ValueTask<MirrorPulseNamespaceWorkAdmission.RecoveryLease> EnterDisabledLocalReplacementAsync(
            RootRegistration root, Guid operationId, Guid memberId, CancellationToken requestCancellation) =>
            EnterDisabledLocalOperationAsync(root, async token =>
            {
                var original = await catalog!.ReadNamespaceReplacementExecutionAsync(operationId, token).ConfigureAwait(false);
                if (original is not null && (original.Intent.RootId != root.RootId || original.Intent.MemberId != memberId || original.Intent.Version != 1))
                    throw new InvalidOperationException("The operation ID does not own a controlled file replacement in this disabled root.");
                return original is not null;
            }, requestCancellation);

        [SupportedOSPlatform("windows10.0.26100")]
        private async ValueTask<MirrorPulseNamespaceWorkAdmission.RecoveryLease> EnterDisabledLocalOperationAsync(
            RootRegistration root, Func<CancellationToken, ValueTask<bool>> hasOriginalLocalOperation,
            CancellationToken requestCancellation)
        {
            if (root.State != RootRegistrationState.Disabled)
                throw new ArgumentException("Closed local operation admission requires its disabled root.");
            if (namespaceWork is null || catalog is null || router is null || _namespaceExecution is null ||
                _namespaceActor is null || _permissions is null || _startupProtection is null)
                throw new NotSupportedException("Disabled local operations require the protected Host namespace boundary.");
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(requestCancellation, _admissionShutdown.Token);
            var drained = await namespaceWork.WaitForRecoveryAsync([root.RootId], stop.Token).ConfigureAwait(false);
            try
            {
                // Original replay retains only the requested local operation's ownership.
                // Its coordinator still validates the exact immutable request and execution.
                if (!await hasOriginalLocalOperation(stop.Token).ConfigureAwait(false))
                {
                    await WithInstanceLibraryAsync(root.InstanceId, async token =>
                    {
                        var anchor = RequireCurrentStartupAnchor();
                        var member = await catalog.ReadNamespaceMemberByBindingAsync(anchor.Original.LocalObject, token).ConfigureAwait(false)
                            ?? throw new InvalidDataException("Disabled local work lost its live sync-root anchor.");
                        var audit = await new MirrorPulseNamespaceCurrentTreeAuditCoordinator(fileSystem, catalog, router,
                            _namespaceExecution, _namespaceActor, _permissions).AuditRootAsync(member.MemberId, anchor, root.RootId, token).ConfigureAwait(false);
                        if (audit.Inventory.FencedRoots.Count != 0 || _startupProtection != anchor || router.FindRegistration(root.RootId) != root)
                            throw new InvalidOperationException("New disabled local work requires its current unfenced Host audit.");
                        return true;
                    }, stop.Token).ConfigureAwait(false);
                }
                // Disposal leaves ordinary work closed. Each coordinator retains
                // its normal-user, actor, namespace-role and original-operation checks.
                return drained;
            }
            catch { await drained.DisposeAsync().ConfigureAwait(false); throw; }
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public ValueTask<MirrorPulseNamespaceMemberRegistration> ExecuteNamespaceImportAsync(Guid operationId,
            CancellationToken cancellationToken) => ExecuteNamespaceImportCoreAsync(operationId, cancellationToken);

        [SupportedOSPlatform("windows10.0.26100")]
        private async ValueTask<MirrorPulseNamespaceMemberRegistration> ExecuteNamespaceImportCoreAsync(Guid operationId,
            CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            RequireImportBoundary();
            var status = await ReadNamespaceImportStatusAsync(operationId, cancellationToken).ConfigureAwait(false);
            var birth = (await catalog!.ReadNamespaceBirthAsync(operationId, cancellationToken).ConfigureAwait(false))!;
            var registration = router!.Registrations.Single(root => root.RootId == birth.RootId);
            await using var admission = namespaceWork is null ? null :
                await namespaceWork.EnterPendingOperationAsync(registration.RootId, cancellationToken).ConfigureAwait(false);
            var inputs = new MirrorPulseLocalImportStagingStore(new MirrorPulseStoragePaths(syncRootPath, dataRootPath));
            MirrorPulseNamespaceMemberRegistration result;
            if (!status.ContentRecorded && !status.Registered)
            {
                await using var input = await _namespaceExecution!.RunNormalUserOperationAsync(
                    () => inputs.OpenLeaseAsync(operationId, new(status.Length, status.Sha256), cancellationToken)).ConfigureAwait(false);
                result = await WithInstanceLibraryAsync(registration.InstanceId, token =>
                    new MirrorPulseNamespaceCreationCoordinator(fileSystem, state, catalog, router, _namespaceExecution!, _namespaceActor!)
                        .ExecuteImportAsync(operationId, input, token), cancellationToken).ConfigureAwait(false);
            }
            else
                result = await WithInstanceLibraryAsync(registration.InstanceId, token =>
                    new MirrorPulseNamespaceCreationCoordinator(fileSystem, state, catalog, router, _namespaceExecution!, _namespaceActor!)
                        .ExecuteImportAsync(operationId, null, token), cancellationToken).ConfigureAwait(false);
            // Membership is durable before reclaiming input; closing its lease precedes deletion.
            await _namespaceExecution!.RunNormalUserOperationAsync(() => { inputs.RemoveCompleted(operationId); return Task.CompletedTask; }).ConfigureAwait(false);
            return result;
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public ValueTask<MirrorPulseNamespaceImportStatus> ReadNamespaceImportStatusAsync(Guid operationId,
            CancellationToken cancellationToken)
        {
            RequireImportBoundary();
            // Large imports retain the actor while copying. Historical status must remain queryable then.
            return new(catalog!.ReadNamespaceImportStatusAsync(operationId, cancellationToken));
        }

        [SupportedOSPlatform("windows10.0.26100")]
        private void RequireImportBoundary()
        {
            if (router is null || catalog is null || _namespaceExecution is null || _namespaceActor is null)
                throw new NotSupportedException("Controlled imports require the Host namespace boundary.");
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public ValueTask<MirrorPulseNamespaceReplacementExecution> PrepareNamespaceReplacementAsync(Guid operationId, Guid memberId,
            string sourcePath, CancellationToken cancellationToken) =>
            PrepareNamespaceReplacementCoreAsync(operationId, memberId, sourcePath, cancellationToken);

        [SupportedOSPlatform("windows10.0.26100")]
        private async ValueTask<MirrorPulseNamespaceReplacementExecution> PrepareNamespaceReplacementCoreAsync(Guid operationId, Guid memberId,
            string sourcePath, CancellationToken cancellationToken)
        {
            RequireImportBoundary();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            var historical = await catalog!.ReadNamespaceReplacementExecutionAsync(operationId, cancellationToken).ConfigureAwait(false);
            if (historical is not null)
            {
                if (historical.Intent.MemberId != memberId || historical.Action is null)
                    throw new InvalidOperationException("The existing replacement admission cannot replay this preparation.");
                return historical;
            }
            var original = await catalog.ReadNamespaceMemberProtectionSnapshotAsync(memberId, cancellationToken).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The replacement member is not registered.");
            if (original.Context.Member.IsDirectory || original.Context.Member.RootId is not { } rootId)
                throw new InvalidOperationException("Replacement requires a managed root file.");
            var root = router!.Registrations.Single(candidate => candidate.RootId == rootId);
            using var admission = root.State == RootRegistrationState.Disabled ? null : namespaceWork?.Enter([rootId]);
            await using var disabledAdmission = root.State == RootRegistrationState.Disabled
                ? await EnterDisabledLocalReplacementAsync(root, operationId, memberId, cancellationToken).ConfigureAwait(false) : null;
            // The original request may have been admitted while waiting for the closed-root drain.
            // Historical replay must not restage an input or inspect today's replacement bytes.
            if (disabledAdmission is not null &&
                await catalog.ReadNamespaceReplacementExecutionAsync(operationId, cancellationToken).ConfigureAwait(false) is { } replay)
            {
                if (replay.Intent.MemberId != memberId || replay.Action is null)
                    throw new InvalidOperationException("The existing replacement admission cannot replay this preparation.");
                return replay;
            }
            var inputs = new MirrorPulseLocalImportStagingStore(new MirrorPulseStoragePaths(syncRootPath, dataRootPath));
            var materialized = await WithCurrentLibraryAsync(token => new MirrorPulseNamespaceReplacementPreparationCoordinator(fileSystem,
                state, catalog, router, _namespaceExecution!, _namespaceActor!, _scheduler, inputs, mayDispatch ?? (_ => false))
                .MaterializeAsync(operationId, original, sourcePath, token), cancellationToken).ConfigureAwait(false);
            return await WithAdmittedInstanceLibraryAsync(root.InstanceId, (instances, token) =>
                new MirrorPulseNamespaceReplacementPreparationCoordinator(fileSystem, state, catalog, router, _namespaceExecution!,
                    _namespaceActor!, instances, inputs, mayDispatch ?? (_ => false))
                    .PrepareMaterializedAsync(operationId, memberId, materialized, token), cancellationToken).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public ValueTask<MirrorPulseNamespaceReplacementCompletion> ExecuteNamespaceReplacementAsync(Guid operationId,
            CancellationToken cancellationToken) => ExecuteNamespaceReplacementCoreAsync(operationId, cancellationToken);

        [SupportedOSPlatform("windows10.0.26100")]
        private async ValueTask<MirrorPulseNamespaceReplacementCompletion> ExecuteNamespaceReplacementCoreAsync(Guid operationId,
            CancellationToken cancellationToken)
        {
            RequireImportBoundary();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            var facts = await catalog!.ReadNamespaceReplacementExecutionAsync(operationId, cancellationToken).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The replacement admission is not registered.");
            var root = router!.Registrations.Single(candidate => candidate.RootId == facts.Intent.RootId);
            var pending = (await catalog.ReadPendingNamespaceInitializationsAsync(cancellationToken).ConfigureAwait(false))
                .SingleOrDefault(initialization => initialization.Intent.ReplacementOperationId == operationId);
            var paths = new MirrorPulseStoragePaths(syncRootPath, dataRootPath);
            var inputs = new MirrorPulseLocalImportStagingStore(paths);
            ValueTask<MirrorPulseNamespaceReplacementCompletion> ExecuteAsync(IMirrorPulseInstanceScheduler instances, CancellationToken token) =>
                new MirrorPulseNamespaceReplacementExecutor(fileSystem, catalog, router, _namespaceExecution!,
                    _namespaceActor!, instances, inputs, new(paths)).ExecuteAsync(operationId, token);

            var currentAction = facts.RoleActions.Count == 0 ? facts.Action : facts.RoleActions[^1].Action;
            bool recoverRoot = pending is not null || currentAction is not null && currentAction.RoleSid != _namespaceExecution!.RoleSid.Value &&
                await catalog.ReadNamespaceReplacementCompletionAsync(operationId, cancellationToken).ConfigureAwait(false) is null;
            MirrorPulseNamespaceReplacementCompletion result;
            if (recoverRoot)
            {
                if (namespaceWork is null || _permissions is null || _startupProtection is null)
                    throw new NotSupportedException("Replacement restart requires the protected Host namespace boundary.");
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _admissionShutdown.Token);
                await using var recovery = await namespaceWork.WaitForRecoveryAsync([root.RootId], stop.Token).ConfigureAwait(false);
                result = await WithAdmittedInstanceLibraryAsync(root.InstanceId, async (instances, token) =>
                {
                    var anchor = RequireCurrentStartupAnchor();
                    var retained = (await catalog.ReadPendingNamespaceInitializationsAsync(token).ConfigureAwait(false))
                        .SingleOrDefault(initialization => initialization.Intent.ReplacementOperationId == operationId);
                    var completed = await catalog.ReadNamespaceReplacementCompletionAsync(operationId, token).ConfigureAwait(false);
                    if (retained is null && completed is not null)
                    {
                        // A concurrent retry finished before this queued recovery took ownership.
                        // Freshly audit the current root before returning its original result.
                        var member = await catalog.ReadNamespaceMemberByBindingAsync(anchor.Original.LocalObject, token).ConfigureAwait(false)
                            ?? throw new InvalidDataException("Replacement lost its retained sync-root anchor.");
                        var audit = await new MirrorPulseNamespaceCurrentTreeAuditCoordinator(fileSystem, catalog, router, _namespaceExecution!,
                            _namespaceActor!, _permissions).AuditRootAsync(member.MemberId, anchor, root.RootId, token).ConfigureAwait(false);
                        if (audit.Inventory.FencedRoots.Count != 0)
                            return completed;
                    }
                    else
                    {
                        await using var initialized = await new MirrorPulseNamespaceCurrentTreeRecoveryCoordinator(fileSystem, catalog, router,
                            _namespaceExecution!, _namespaceActor!, instances, _permissions).RecoverReplacementRootAsync(
                            retained?.Intent.OperationId ?? Guid.NewGuid(), root.RootId, operationId,
                            async recoveryToken => completed = await ExecuteAsync(instances, recoveryToken).ConfigureAwait(false), token).ConfigureAwait(false);
                        if (initialized.Completion.RoleSid != _namespaceExecution!.RoleSid.Value)
                            throw new InvalidOperationException("Replacement root audit must retain this Host's effective role.");
                    }
                    if (_startupProtection != anchor || router.FindRegistration(root.RootId) != root)
                        throw new InvalidOperationException("Replacement readmission requires its original current Host and root route.");
                    if (root.State == RootRegistrationState.Active) recovery.CompleteAfterFreshAudit();
                    return completed ?? throw new InvalidDataException("Replacement current-tree recovery lost its completed original operation.");
                }, stop.Token).ConfigureAwait(false);
            }
            else
            {
                await using var admission = namespaceWork is null ? null :
                    await namespaceWork.EnterPendingOperationAsync(root.RootId, cancellationToken).ConfigureAwait(false);
                result = await WithAdmittedInstanceLibraryAsync(root.InstanceId, ExecuteAsync, cancellationToken).ConfigureAwait(false);
            }
            await _namespaceExecution!.RunNormalUserOperationAsync(() => { inputs.RemoveCompleted(operationId); return Task.CompletedTask; }).ConfigureAwait(false);
            return result;
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public ValueTask<MirrorPulseNamespaceReplacementStatus> ReadNamespaceReplacementStatusAsync(Guid operationId,
            CancellationToken cancellationToken)
        {
            if (catalog is null) throw new NotSupportedException("Replacement status requires the Host catalog.");
            return new(catalog.ReadNamespaceReplacementStatusAsync(operationId, cancellationToken));
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public ValueTask ChangeFileAvailabilityAsync(string relativePath, bool pin, Action beginCommit, CancellationToken cancellationToken) =>
            ChangeAvailabilityCoreAsync(relativePath, pin, beginCommit, false, cancellationToken);

        [SupportedOSPlatform("windows10.0.26100")]
        private async ValueTask ChangeAvailabilityCoreAsync(string relativePath, bool pin, Action beginCommit, bool shell, CancellationToken cancellationToken)
        {
            if (router is null || catalog is null || _namespaceExecution is null || _namespaceActor is null ||
                mayDispatch is null || namespaceWork is null)
                throw new NotSupportedException("Availability requires the active namespace boundary.");
            var file = fileSystem.GetFile(relativePath);
            var route = router.ResolveCurrentPath(file.FullPath);
            var root = router.GetRegistration(route.InstanceId, route.RootKey);
            using var admission = namespaceWork.Enter([root.RootId]);
            var service = new MirrorPulseFileAvailability(catalog, router, _namespaceExecution, _namespaceActor, mayDispatch,
                provider as MirrorPulseDemandProvider);
            // Hydration calls back into the Worker. Never reserve its instance scheduler while waiting for data.
            ValueTask<bool> Apply(CancellationToken token) =>
                service.ChangeAsync(file, root, state.OpenStore, pin, beginCommit, token, shell);
            try
            {
                if (pin) await WithCurrentLibraryAsync(Apply, cancellationToken).ConfigureAwait(false);
                else await WithInstanceLibraryAsync(root.InstanceId, Apply, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            {
                error.Data["MirrorPulse.AvailabilityStage"] = service.Stage;
                throw;
            }
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public async Task RestoreAsync(RemovalCheckpoint checkpoint, RemovalPlan plan, Func<Task> register, Action<RegistrationStage> phase, CancellationToken token)
        {
            if (router is null || catalog is null || _namespaceExecution is null || _namespaceActor is null || transfers is null)
                throw new NotSupportedException("Remount requires a complete Host runtime.");
            phase(RegistrationStage.CheckOriginals);
            var restore = new MirrorPulseRemount(fileSystem, catalog, router, transfers);
            var releases = await _namespaceExecution.RunNormalUserOperationAsync(() =>
                restore.VerifyOriginalsAsync(checkpoint, plan, token)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            phase(RegistrationStage.Register);
            await register().ConfigureAwait(false);
            // The journal, upload pump, remote poller and ordinary namespace admission
            // remain stopped until the next independent Host startup.
            phase(RegistrationStage.StartProjection);
            await StartLibraryAsync(token).ConfigureAwait(false);
            await _namespaceExecution.RunNormalUserOperationAsync(() => restore.ProjectAsync(plan, releases, phase, token)).ConfigureAwait(false);
            await _namespaceExecution.RunNormalUserOperationAsync(() =>
                restore.ProjectOnlineAsync(releases, state.OpenStore, _namespaceExecution, _namespaceActor, phase, token)).ConfigureAwait(false);
            phase(RegistrationStage.VerifyProjection);
            var fresh = await _namespaceExecution.RunNormalUserOperationAsync(() =>
                restore.VerifyOriginalsAsync(checkpoint, plan, token)).ConfigureAwait(false);
            await _namespaceExecution.RunNormalUserOperationAsync(() => restore.VerifyLocalTreeAsync(plan, fresh, true, token)).ConfigureAwait(false);
            phase(RegistrationStage.CompleteDirectories);
            await _namespaceExecution.RunNormalUserOperationAsync(() => restore.CompleteDirectoriesAsync(plan, token)).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask PrepareRemovalAsync(string digest, bool releaseOnline, Action<RemovalPlan> commit, Action<RegistrationStage> phase,
            CancellationToken token)
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) || router is null || catalog is null ||
                _namespaceExecution is null || _namespaceActor is null || namespaceWork is null || transfers is null ||
                mayDispatch is null || _transferJournal is not { IsStarted: true } feed)
                throw new NotSupportedException("Removal requires an active namespace, journal and Worker service.");
            var roots = router.Registrations.ToArray();
            if (roots.Length == 0 || roots.Any(root => root.State != RootRegistrationState.Active ||
                root.IsRetired || !namespaceWork.IsAdmitted(root.RootId) || !mayDispatch(root.InstanceId)))
                throw new InvalidOperationException("All deployed roots must be active before removal.");
            var inspector = new MirrorPulseNamespaceMemberInspector(fileSystem, catalog, router, _namespaceExecution, _namespaceActor);
            phase(RegistrationStage.Preview);
            var candidates = new List<MirrorPulseRemovalInventory.Entry>();
            var preview = await WithCurrentLibraryAsync(stop =>
                MirrorPulseRemovalInventory.ReadAsync(fileSystem, inspector, catalog, stop, candidates), token).ConfigureAwait(false);
            preview.RequireConfirmed(digest);
            phase(RegistrationStage.Recall);
            long required = MirrorPulseRemovalInventory.RequiredHydrationBytes(candidates, releaseOnline);
            if (required > 0 && new DriveInfo(Path.GetPathRoot(syncRootPath)!).AvailableFreeSpace < required)
                throw new IOException("There is not enough free space to retain the requested files.");
            // Hydration calls into the Worker. Never hold its scheduler or drain during recall.
            foreach (var entry in candidates.Where(entry => !entry.Directory &&
                (entry.Availability == nameof(CloudContentAvailability.PartiallyAvailable) ||
                !releaseOnline && entry.Availability == nameof(CloudContentAvailability.OnlineOnly))))
            {
                var file = fileSystem.GetFile(entry.Path);
                var address = router.ResolveCurrentPath(file.FullPath);
                using var admission = namespaceWork.Enter([router.GetRegistration(address.InstanceId, address.RootKey).RootId]);
                await _namespaceExecution.RunNormalUserOperationAsync(async () =>
                {
                    await using var lease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(file, router, token).ConfigureAwait(false);
                    if ((await lease.InspectAsync(token).ConfigureAwait(false)).LocalObject != entry.Binding)
                        throw new InvalidDataException("The hydration target changed.");
                    await file.HydrateAsync(CloudFileRange.WholeFile, token).ConfigureAwait(false);
                }).ConfigureAwait(false);
            }
            phase(RegistrationStage.Drain);
            await using var drain = await namespaceWork.BeginRecoveryAsync(roots.Select(root => root.RootId), token).ConfigureAwait(false);
            await WithAdmittedInstancesLibraryAsync(roots.Select(root => root.InstanceId).Distinct(), async (_, stop) =>
            {
                phase(RegistrationStage.CheckWork);
                if (!router.Registrations.SequenceEqual(roots) ||
                    (await catalog.ReadNamespaceDispatchFencedRootsAsync(stop).ConfigureAwait(false)).Count != 0 ||
                    await catalog.AnyIncompleteMutationAsync(_ => true, stop).ConfigureAwait(false) ||
                    (await catalog.ReadPendingConflictPageAsync(1, null, stop).ConfigureAwait(false)).Items.Count != 0)
                    throw new InvalidOperationException("Resolve pending work before disconnecting.");
                phase(RegistrationStage.CheckJournal);
                await RequireQuietFeedAsync(feed, stop).ConfigureAwait(false);
                phase(RegistrationStage.CheckRoot);
                await MirrorPulseNamespaceCurrentRootSelector.SelectAsync(fileSystem, catalog, roots, stop).ConfigureAwait(false);
                phase(RegistrationStage.CheckInventory);
                var entries = new List<MirrorPulseRemovalInventory.Entry>();
                var current = await MirrorPulseRemovalInventory.ReadAsync(fileSystem, inspector, catalog, stop, entries).ConfigureAwait(false);
                current.RequireMaterialized(candidates, entries, releaseOnline);
                var availability = new MirrorPulseFileAvailability(catalog, router, _namespaceExecution, _namespaceActor, mayDispatch);
                var proof = new MirrorPulseRemovalProof(fileSystem, catalog, router, state.OpenStore, transfers, availability, mayDispatch);
                var expected = await _namespaceExecution.RunNormalUserOperationAsync(() => proof.VerifyAsync(entries, releaseOnline, phase, stop)).ConfigureAwait(false);
                phase(RegistrationStage.CheckJournal);
                await RequireQuietFeedAsync(feed, stop).ConfigureAwait(false);
                phase(RegistrationStage.CheckInventory);
                var final = await MirrorPulseRemovalInventory.ReadAsync(fileSystem, inspector, catalog, stop).ConfigureAwait(false);
                if (await catalog.HasDisconnectBlockerAsync(stop).ConfigureAwait(false))
                    throw new InvalidOperationException("Resolve blocked local work before disconnecting.");
                final.RequireConfirmed(current.InventorySha256!);
                stop.ThrowIfCancellationRequested();
                phase(RegistrationStage.Commit);
                commit(expected);
                return true;
            }, token).ConfigureAwait(false);
        }

        private static async Task RequireQuietFeedAsync(CloudLocalChangeFeed feed, CancellationToken token)
        {
            var scan = await feed.BeginScanAsync(token).ConfigureAwait(false);
            if (scan.RequiresFullRescan) throw new InvalidOperationException("Reconcile the local journal before removal.");
            long after = 0;
            while (true)
            {
                var page = await feed.ReadAfterMetadataValidationAsync(scan, after, 128, token).ConfigureAwait(false);
                if (page.RequiresFullRescan || page.Changes.Any())
                    throw new InvalidOperationException("Pending local changes prevent removal.");
                if (!page.HasMore) return;
                if (page.LastScannedSequence <= after || page.LastScannedSequence > scan.ThroughSequence)
                    throw new InvalidDataException("Cannot verify the removal journal boundary.");
                after = page.LastScannedSequence;
            }
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public ValueTask<MirrorPulseRemovalInventory> PreviewRemovalAsync(CancellationToken token)
        {
            if (router is null || catalog is null || _namespaceExecution is null || _namespaceActor is null)
                throw new NotSupportedException("Removal preview requires the Host namespace boundary.");
            var inspector = new MirrorPulseNamespaceMemberInspector(fileSystem, catalog, router, _namespaceExecution, _namespaceActor);
            return WithCurrentLibraryAsync(stop => MirrorPulseRemovalInventory.ReadAsync(fileSystem, inspector, catalog, stop), token);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask<MirrorPulseNamespaceMemberInspection> InspectNamespaceMemberAsync(string relativePath,
            bool isDirectory, CancellationToken cancellationToken)
        {
            if (router is null || catalog is null || _namespaceExecution is null || _namespaceActor is null)
                throw new NotSupportedException("Membership inspection requires the Host namespace boundary.");
            return await WithCurrentLibraryAsync(token => new MirrorPulseNamespaceMemberInspector(fileSystem, catalog, router, _namespaceExecution, _namespaceActor)
                .InspectAsync(relativePath, isDirectory, token), cancellationToken).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask<IReadOnlyList<MirrorPulseNamespaceMemberTreeEntry>> ReadNamespaceMemberTreeAsync(Guid memberId,
            CancellationToken cancellationToken)
        {
            if (catalog is null) throw new NotSupportedException("Namespace tree reads require the Host catalog.");
            return await catalog.ReadNamespaceMemberTreeAsync(memberId, cancellationToken).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public ValueTask<MirrorPulseNamespaceMemberMoveIntent> PrepareNamespaceMemberMoveAsync(Guid operationId, Guid memberId,
            Guid targetParentMemberId, string targetName, CancellationToken cancellationToken) =>
            PrepareNamespaceMemberMoveCoreAsync(operationId, memberId, targetParentMemberId, targetName, cancellationToken);

        [SupportedOSPlatform("windows10.0.26100")]
        private async ValueTask<MirrorPulseNamespaceMemberMoveIntent> PrepareNamespaceMemberMoveCoreAsync(Guid operationId, Guid memberId,
            Guid targetParentMemberId, string targetName, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            if (router is null || catalog is null || _namespaceExecution is null || _namespaceActor is null)
                throw new NotSupportedException("Controlled move preparation requires the Host namespace boundary.");
            var member = await catalog.ReadNamespaceMemberAsync(memberId, cancellationToken).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The source member is not registered.");
            var registration = router.Registrations.Single(root => root.RootId == member.RootId);
            using var admission = registration.State == RootRegistrationState.Disabled ? null : namespaceWork?.Enter([registration.RootId]);
            await using var disabledAdmission = registration.State == RootRegistrationState.Disabled
                ? await EnterDisabledLocalMoveAsync(registration, operationId, cancellationToken).ConfigureAwait(false) : null;
            return await WithInstanceLibraryAsync(registration.InstanceId, token =>
                new MirrorPulseNamespaceMemberMoveCoordinator(fileSystem, state, catalog, router, _namespaceExecution, _namespaceActor)
                    .PrepareAsync(operationId, memberId, targetParentMemberId, targetName, token), cancellationToken).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public ValueTask<MirrorPulseNamespaceMemberMoveCompletion> ExecuteNamespaceMemberMoveAsync(Guid operationId,
            CancellationToken cancellationToken) => ExecuteNamespaceMemberMoveCoreAsync(operationId, cancellationToken);

        [SupportedOSPlatform("windows10.0.26100")]
        private async ValueTask<MirrorPulseNamespaceMemberMoveCompletion> ExecuteNamespaceMemberMoveCoreAsync(
            Guid operationId, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            if (router is null || catalog is null || _namespaceExecution is null || _namespaceActor is null)
                throw new NotSupportedException("Controlled member moves require the Host namespace boundary.");
            var intent = await catalog.ReadNamespaceMemberMoveAsync(operationId, cancellationToken).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The move admission is not registered.");
            var registration = router.Registrations.Single(root => root.RootId == intent.RootId);
            await using var admission = namespaceWork is null ? null :
                await namespaceWork.EnterPendingOperationAsync(registration.RootId, cancellationToken).ConfigureAwait(false);
            // Drain earlier instance work before entering the namespace actor. Subsequent dispatch
            // rechecks the durable root fence after acquiring this same scheduler.
            return await WithInstanceLibraryAsync(registration.InstanceId, token =>
                new MirrorPulseNamespaceMemberMoveCoordinator(fileSystem, state, catalog, router, _namespaceExecution, _namespaceActor)
                    .ExecuteAsync(operationId, token), cancellationToken).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask<MirrorPulseNamespaceMemberMoveStatus> ReadNamespaceMemberMoveStatusAsync(Guid operationId,
            CancellationToken cancellationToken)
        {
            if (catalog is null) throw new NotSupportedException("Move status requires the Host catalog.");
            return await catalog.ReadNamespaceMemberMoveStatusAsync(operationId, cancellationToken).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The move operation is not registered.");
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public ValueTask<MirrorPulseNamespaceRetirement> PrepareNamespaceMemberRetirementAsync(Guid operationId,
            Guid memberId, CancellationToken cancellationToken) =>
            PrepareNamespaceMemberRetirementCoreAsync(operationId, memberId, cancellationToken);

        [SupportedOSPlatform("windows10.0.26100")]
        private async ValueTask<MirrorPulseNamespaceRetirement> PrepareNamespaceMemberRetirementCoreAsync(Guid operationId,
            Guid memberId, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            if (router is null || catalog is null || _namespaceExecution is null || _namespaceActor is null)
                throw new NotSupportedException("Controlled retirement preparation requires the Host namespace boundary.");
            var member = await catalog.ReadNamespaceMemberAsync(memberId, cancellationToken).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The retirement member is not registered.");
            var registration = router.Registrations.Single(root => root.RootId == member.RootId);
            using var admission = registration.State == RootRegistrationState.Disabled ? null : namespaceWork?.Enter([registration.RootId]);
            await using var disabledAdmission = registration.State == RootRegistrationState.Disabled
                ? await EnterDisabledLocalRetirementAsync(registration, operationId, cancellationToken).ConfigureAwait(false) : null;
            return await WithInstanceLibraryAsync(registration.InstanceId, token =>
                new MirrorPulseNamespaceRetirementCoordinator(fileSystem, catalog, router, _namespaceExecution, _namespaceActor)
                    .PrepareAsync(operationId, memberId, token), cancellationToken).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public ValueTask<MirrorPulseNamespaceRetirement> ExecuteNamespaceMemberRetirementAsync(Guid operationId,
            CancellationToken cancellationToken) => ExecuteNamespaceMemberRetirementCoreAsync(operationId, cancellationToken);

        [SupportedOSPlatform("windows10.0.26100")]
        private async ValueTask<MirrorPulseNamespaceRetirement> ExecuteNamespaceMemberRetirementCoreAsync(Guid operationId,
            CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            if (router is null || catalog is null || _namespaceExecution is null || _namespaceActor is null)
                throw new NotSupportedException("Controlled retirements require the Host namespace boundary.");
            var retirement = await catalog.ReadNamespaceRetirementAsync(operationId, cancellationToken).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The retirement admission is not registered.");
            var registration = router.Registrations.Single(root => root.RootId == retirement.Intent.RootId);
            await using var admission = namespaceWork is null ? null :
                await namespaceWork.EnterPendingOperationAsync(registration.RootId, cancellationToken).ConfigureAwait(false);
            return await WithInstanceLibraryAsync(registration.InstanceId, token =>
                new MirrorPulseNamespaceRetirementCoordinator(fileSystem, catalog, router, _namespaceExecution, _namespaceActor)
                    .ExecuteAsync(operationId, token), cancellationToken).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask<MirrorPulseNamespaceRetirement> ReadNamespaceMemberRetirementAsync(Guid operationId,
            CancellationToken cancellationToken)
        {
            if (catalog is null) throw new NotSupportedException("Retirement receipts require the Host catalog.");
            return await catalog.ReadNamespaceRetirementAsync(operationId, cancellationToken).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The retirement operation is not registered.");
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public ValueTask<MirrorPulseNamespaceRetirementBatch> PrepareNamespaceRetirementBatchAsync(Guid operationId,
            Guid memberId, CancellationToken cancellationToken) =>
            PrepareNamespaceRetirementBatchCoreAsync(operationId, memberId, cancellationToken);

        [SupportedOSPlatform("windows10.0.26100")]
        private async ValueTask<MirrorPulseNamespaceRetirementBatch> PrepareNamespaceRetirementBatchCoreAsync(Guid operationId,
            Guid memberId, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            if (router is null || catalog is null || _namespaceExecution is null || _namespaceActor is null)
                throw new NotSupportedException("Subtree retirement requires the Host namespace boundary.");
            var member = await catalog.ReadNamespaceMemberAsync(memberId, cancellationToken).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The retirement member is not registered.");
            var registration = router.Registrations.Single(root => root.RootId == member.RootId);
            using var admission = registration.State == RootRegistrationState.Disabled ? null : namespaceWork?.Enter([registration.RootId]);
            await using var disabledAdmission = registration.State == RootRegistrationState.Disabled
                ? await EnterDisabledLocalOperationAsync(registration, async token =>
                {
                    var original = await catalog.ReadNamespaceRetirementBatchAsync(operationId, token).ConfigureAwait(false);
                    if (original is not null && (original.Version != 1 || original.RootId != registration.RootId ||
                        original.MemberId != memberId || original.RemoteEntry is not null || original.RemoteConflictCommandId is not null))
                        throw new InvalidOperationException("The operation ID does not own this controlled subtree retirement in the disabled root.");
                    return original is not null;
                }, cancellationToken).ConfigureAwait(false)
                : null;
            return await WithInstanceLibraryAsync(registration.InstanceId, token =>
                new MirrorPulseNamespaceRetirementCoordinator(fileSystem, catalog, router, _namespaceExecution, _namespaceActor)
                    .PrepareBatchAsync(operationId, memberId, token), cancellationToken).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public ValueTask<MirrorPulseNamespaceRetirementBatch> ExecuteNamespaceRetirementBatchAsync(Guid operationId,
            CancellationToken cancellationToken) => ExecuteNamespaceRetirementBatchCoreAsync(operationId, cancellationToken);

        [SupportedOSPlatform("windows10.0.26100")]
        private async ValueTask<MirrorPulseNamespaceRetirementBatch> ExecuteNamespaceRetirementBatchCoreAsync(Guid operationId,
            CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            if (router is null || catalog is null || _namespaceExecution is null || _namespaceActor is null)
                throw new NotSupportedException("Subtree retirement requires the Host namespace boundary.");
            var batch = await catalog.ReadNamespaceRetirementBatchAsync(operationId, cancellationToken).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The retirement batch is not registered.");
            var registration = router.Registrations.Single(root => root.RootId == batch.RootId);
            var coordinator = new MirrorPulseNamespaceRetirementCoordinator(fileSystem, catalog, router, _namespaceExecution, _namespaceActor)
            { Checkpoint = controlledRetirementCheckpoint };
            if (batch.RemoteEntry is null && batch.RemoteConflictCommandId is null &&
                ((batch.Phase == MirrorPulseNamespaceRetirementBatchPhase.Prepared && NamespaceStartupResults.Any(result =>
                    result.RootId == batch.RootId && result.OperationId == operationId && result.RecoveryCode == "PendingNamespaceOperationRecoveryRequired")) ||
                    (await catalog.ReadPendingNamespaceInitializationsAsync(cancellationToken).ConfigureAwait(false))
                        .Any(initialization => initialization.Intent.RetirementBatchOperationId == operationId)))
            {
                if (namespaceWork is null || _permissions is null || _startupProtection is null)
                    throw new NotSupportedException("Retirement restart requires the protected Host namespace boundary.");
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _admissionShutdown.Token);
                await using var recovery = await namespaceWork.WaitForRecoveryAsync([registration.RootId], stop.Token).ConfigureAwait(false);
                return await WithAdmittedInstanceLibraryAsync(registration.InstanceId, async (instances, token) =>
                {
                    var anchor = RequireCurrentStartupAnchor();
                    var retained = (await catalog.ReadPendingNamespaceInitializationsAsync(token).ConfigureAwait(false))
                        .SingleOrDefault(initialization => initialization.Intent.RetirementBatchOperationId == operationId);
                    var current = await catalog.ReadNamespaceRetirementBatchAsync(operationId, token).ConfigureAwait(false)
                        ?? throw new InvalidDataException("The original retirement batch disappeared during recovery.");
                    if (retained is null && current.Phase == MirrorPulseNamespaceRetirementBatchPhase.Completed)
                    {
                        var member = await catalog.ReadNamespaceMemberByBindingAsync(anchor.Original.LocalObject, token).ConfigureAwait(false)
                            ?? throw new InvalidDataException("Retirement recovery lost the original sync-root anchor.");
                        var audit = await new MirrorPulseNamespaceCurrentTreeAuditCoordinator(fileSystem, catalog, router,
                            _namespaceExecution, _namespaceActor, _permissions).AuditRootAsync(member.MemberId, anchor, registration.RootId, token).ConfigureAwait(false);
                        if (audit.Inventory.FencedRoots.Count != 0) return current;
                    }
                    else
                    {
                        Guid initialization = retained?.Intent.OperationId ?? Guid.NewGuid();
                        await using var initialized = await new MirrorPulseNamespaceCurrentTreeRecoveryCoordinator(fileSystem, catalog, router,
                            _namespaceExecution, _namespaceActor, instances, _permissions).RecoverRetirementBatchRootAsync(
                            initialization, registration.RootId, operationId,
                            async recoveryToken => current = await coordinator.ExecuteBatchAsync(operationId, initialization, recoveryToken).ConfigureAwait(false),
                            token).ConfigureAwait(false);
                        if (initialized.Completion.RoleSid != _namespaceExecution.RoleSid.Value)
                            throw new InvalidOperationException("Retirement root audit must retain this Host's effective role.");
                    }
                    if (_startupProtection != anchor || router.FindRegistration(registration.RootId) != registration)
                        throw new InvalidOperationException("Retirement readmission requires its original current Host and root route.");
                    if (registration.State == RootRegistrationState.Active) recovery.CompleteAfterFreshAudit();
                    return current;
                }, stop.Token).ConfigureAwait(false);
            }
            await using var admission = namespaceWork is null ? null :
                await namespaceWork.EnterPendingOperationAsync(registration.RootId, cancellationToken).ConfigureAwait(false);
            return await WithInstanceLibraryAsync(registration.InstanceId, token => coordinator.ExecuteBatchAsync(operationId, token),
                cancellationToken).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask<MirrorPulseNamespaceRetirementBatch> ReadNamespaceRetirementBatchAsync(Guid operationId,
            CancellationToken cancellationToken)
        {
            if (catalog is null) throw new NotSupportedException("Subtree receipts require the Host catalog.");
            var batch = await catalog.ReadNamespaceRetirementBatchAsync(operationId, cancellationToken).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The retirement batch is not registered.");
            return MirrorPulseNamespaceRetirementCoordinator.RequireControlledBatchReceipt(batch);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask<MirrorPulseNamespaceBirthRecoveryResult> ExecuteNamespaceBirthRecoveryAsync(
            Guid recoveryId, CancellationToken requestCancellation)
        {
            if (router is null || catalog is null || _namespaceExecution is null || _namespaceActor is null)
                throw new NotSupportedException("Staged birth recovery requires the Host namespace boundary.");
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            var action = await catalog.ReadNamespaceBirthRecoveryActionAsync(recoveryId, requestCancellation).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The recovery action is not registered.");
            var birth = await catalog.ReadNamespaceBirthAsync(action.BirthOperationId, requestCancellation).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The birth admission is not registered.");
            await using var admission = namespaceWork is null ? null : await namespaceWork.EnterPendingOperationAsync(birth.RootId, requestCancellation).ConfigureAwait(false);
            var registration = router.Registrations.Single(root => root.RootId == birth.RootId);
            return await WithInstanceLibraryAsync(registration.InstanceId, stop => _namespaceActor.RunAsync(async token =>
            {
                int separator = birth.RelativePath.LastIndexOf('/');
                string parentPath = separator < 0 ? string.Empty : birth.RelativePath[..separator];
                CloudFile file = fileSystem.GetFile(birth.RelativePath);
                CloudDirectory parent = parentPath.Length == 0 ? fileSystem.Root : fileSystem.GetDirectory(parentPath);
                var coordinator = new MirrorPulseNamespaceBirthRecoveryCoordinator(catalog, router, _namespaceExecution);
                _namespaceActor.AssertAccess();
                MirrorPulseNamespaceBirthRecoveryResult result = null!;
                await _namespaceExecution.RunNamespaceOperationAsync(async () =>
                {
                    result = await coordinator.ExecuteStagedFileAsync(recoveryId, file, parent, token).ConfigureAwait(false);
                }).ConfigureAwait(false);
                return result;
            }, stop), requestCancellation).ConfigureAwait(false);
        }

        public async ValueTask StartAsync(CancellationToken cancellationToken)
        {
            _providerDiagnostics = new(Path.Combine(dataRootPath, "logs", "cloud-files"));
            NoteStartup("LibraryStartBegin");
            await StartLibraryAsync(cancellationToken).ConfigureAwait(false);
            NoteStartup("LibraryStartCompleted");
            NoteStartup("LibraryServicesBegin");
            await StartLibraryServicesAsync(cancellationToken).ConfigureAwait(false);
            NoteStartup("LibraryServicesCompleted");
            if (initializeNamespaceOnStart)
            {
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
                    throw new PlatformNotSupportedException("Automatic namespace startup requires Windows 11 24H2 or later.");
                NoteStartup("NamespaceStartupBegin");
                try
                {
                    await RecoverKeepRemoteBeforeStartupAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (InvalidDataException error)
                {
                    MirrorPulseStartupFailureTrace.Record(error, MirrorPulseStartupFailureSite.KeepRemoteRecovery);
                    throw;
                }
                await WithAdmittedInstancesLibraryAsync(router!.Registrations.Select(root => root.InstanceId).Distinct(),
                    BootstrapNamespaceAsync, cancellationToken).ConfigureAwait(false);
                NoteStartup("NamespaceStartupCompleted");
            }
            if (catalog is not null && router is not null && conflicts is not null && notifications is not null)
            {
                _retainedRecovery = new(catalog, mayDispatch, (instance, token) => WithInstanceLibraryAsync(instance,
                    current => RetainedRemoteBatches(catalog, conflicts, notifications).ResumeAsync(instance, current), token));
                NoteStartup("RetainedRemoteRecoveryBegin");
                await _retainedRecovery.RecoverOnceAsync(cancellationToken).ConfigureAwait(false);
                NoteStartup("RetainedRemoteRecoveryCompleted");
                _retainedRecovery.Start();
            }
            NoteStartup("Started");
        }

        private void NoteStartup(string stage)
        {
            long now = Stopwatch.GetTimestamp();
            long elapsed = _startupCheckpoint == 0 ? 0 : (long)Stopwatch.GetElapsedTime(_startupCheckpoint, now).TotalMilliseconds;
            _startupCheckpoint = now;
            _providerDiagnostics?.RecordStartup(stage, ++_startupSequence, elapsed);
        }

        private async ValueTask RecoverKeepRemoteBeforeStartupAsync(CancellationToken token)
        {
            if (_conflictActions is null) return;
            foreach (var root in router!.Registrations.Where(root => root.State == RootRegistrationState.Active))
            {
                try
                {
                    _ = await MirrorPulseUploadConflictActions.RetryKeepRemoteReconciliationAsync(() =>
                        MirrorPulseUploadConflictActions.RetryKeepRemoteProtectionLossAsync(() =>
                            WithInstanceLibraryAsync(root.InstanceId, stop => (_conflictActions ??
                                throw new InvalidOperationException("The upload conflict action service has not started."))
                                .RecoverKeepRemoteBeforeAuditAsync(root, stop), token)),
                        stop => _uploadPump?.WaitForKeepRemoteReconciliationAsync(stop) ?? ValueTask.FromResult(false),
                        token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                    // A root that still owns an original file start remains fenced in
                    // startup's pending-operation discovery. Other roots can be audited.
                }
            }
        }

        [SupportedOSPlatform("windows10.0.26100")]
        private async ValueTask<bool> RecoverClosedJournalDirectoryMoveAsync(RootRegistration root, Guid operationId,
            MirrorPulseJournalDirectoryMoveRecovery recovery, CancellationToken token)
        {
            if (!ReferenceEquals(_startupProtectionOwner, fileSystem) || namespaceWork is null) return false;
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, _admissionShutdown.Token);
            await using var admission = await namespaceWork.WaitForRecoveryAsync([root.RootId], lifetime.Token).ConfigureAwait(false);
            return await WithAdmittedInstanceLibraryAsync(root.InstanceId, async (instances, stop) =>
            {
                if (router!.FindRegistration(root.RootId) is not { State: RootRegistrationState.Active } current ||
                    current.InstanceId != root.InstanceId || current.UniquenessKey != root.UniquenessKey) return false;
                _ = RequireCurrentStartupAnchor();
                var move = await recovery.PrepareProjectionAsync(operationId,
                    mayDispatch?.Invoke(root.InstanceId) == true, stop).ConfigureAwait(false);
                if (move is null) return false;
                var initializations = await catalog!.ReadPendingNamespaceInitializationsAsync(stop).ConfigureAwait(false);
                var existing = initializations.SingleOrDefault(item => item.Intent.Version == 4 &&
                    item.Intent.Roots.Count == 1 && item.Intent.Roots[0].RootId == root.RootId);
                var coordinator = new MirrorPulseNamespaceCurrentTreeRecoveryCoordinator(fileSystem, catalog, router,
                    _namespaceExecution!, _namespaceActor!, instances, _permissions!);
                Guid auditId = existing?.Intent.OperationId ?? Guid.NewGuid();
                await using var audited = await MirrorPulseJournalReadDiagnostics.AtStageAsync(MirrorPulseJournalReadStage.DirectoryMoveRootAudit,
                    () => coordinator.RecoverJournalDirectoryMoveAsync(auditId, move, stop)).ConfigureAwait(false);
                admission.CompleteAfterFreshAudit();
                NamespaceStartupResults = NamespaceStartupResults.Select(result => result.RootId == root.RootId
                    ? new MirrorPulseNamespaceStartupRoot(root.RootId, auditId, true, null) : result).ToArray();
                return true;
            }, lifetime.Token).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        private async ValueTask<bool> BootstrapNamespaceAsync(IMirrorPulseInstanceScheduler instances, CancellationToken token)
        {
            var site = MirrorPulseStartupFailureSite.TransferRecovery;
            try
            {
                // Original creation receipts, observed targets, native retirements and started ACKs can settle before the new
                // role rotates inherited protection. Startup still audits each root
                // before granting normal admission.
                if (transfers is not null && _transferJournal is not null)
                {
                    var coordinator = TransferCoordinator();
                    foreach (Guid operation in await catalog!.ReadStartedUnpublishedFileTransfersAsync(token).ConfigureAwait(false))
                    {
                        try { await coordinator.SettleObservedFileTransferTargetAsync(operation, token).ConfigureAwait(false); }
                        catch (Exception error) when (error is InvalidDataException or IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                        {
                            // Both roots remain fenced by the original transfer.
                        }
                    }
                    foreach (var (operation, ordinal) in await catalog!.ReadStartedUnregisteredDirectoryTransferBirthsAsync(null, token).ConfigureAwait(false))
                    {
                        try { _ = await coordinator.SettleObservedDirectoryTransferBirthAsync(operation, ordinal, token).ConfigureAwait(false); }
                        catch (Exception error) when (error is InvalidDataException or IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                        {
                            // Both roots remain fenced by the original transfer.
                        }
                    }
                    foreach (Guid operation in await catalog.ReadStartedDirectoryTransferRetirementsAsync(token).ConfigureAwait(false))
                    {
                        try { _ = await coordinator.SettleStartedDirectoryRetirementAsync(operation, token).ConfigureAwait(false); }
                        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                        {
                            // Both roots remain fenced by the original transfer.
                        }
                    }
                    foreach (Guid operation in await catalog.ReadStartedDirectoryTransferAcknowledgementsAsync(token).ConfigureAwait(false))
                    {
                        try { _ = await coordinator.ReplayStartedDirectoryAcknowledgementAsync(operation, token).ConfigureAwait(false); }
                        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                        {
                            // The original retains both fences and startup reports its operation.
                        }
                    }
                }
                site = MirrorPulseStartupFailureSite.RootJournalRecovery;
                if (_rootLabelJournalRecovery is { } rootJournal)
                    foreach (var root in router!.Registrations)
                    {
                        try { _ = await rootJournal.RecoverRootAsync(root.RootId, token).ConfigureAwait(false); }
                        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                        {
                            // The original remains pending and fences this root. Its current
                            // startup outcome reports required recovery without inventing a return.
                        }
                    }
                // Reconcile already committed SDK update outcomes before rotating the old
                // coherent role graph. Uncertain starts retain their original closed root.
                site = MirrorPulseStartupFailureSite.RemoteUpdateRecovery;
                var updateRecovery = new MirrorPulseRemoteUpdateCoordinator(fileSystem, state, catalog!, router!, _namespaceExecution!, _namespaceActor!);
                foreach (var root in router!.Registrations)
                    foreach (var update in await catalog!.ReadPendingNamespaceRemoteUpdatesAsync(root.RootId, token).ConfigureAwait(false))
                    {
                        try { await updateRecovery.SettleRecordedAsync(update, null, token).ConfigureAwait(false); }
                        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                        {
                            // Startup's validated pending-operation discovery leaves this root
                            // closed without replacing its owner with a new initializer.
                        }
                    }
            }
            catch (InvalidDataException error)
            {
                MirrorPulseStartupFailureTrace.Record(error, site);
                throw;
            }
            var started = await new MirrorPulseNamespaceStartupCoordinator(fileSystem, catalog!, router!, _namespaceExecution!,
                _namespaceActor!, instances, _permissions!, namespaceWork!, NoteStartup, RecoverRemoteDeleteBeforeAuditAsync,
                RecoverRemoteDeleteRejectionBeforeAuditAsync).StartAsync(token).ConfigureAwait(false);
            _startupProtection = started.Guard; NamespaceStartupResults = started.Roots;
            _startupProtectionOwner = fileSystem;
            return true;
        }

        private async ValueTask RecoverRemoteDeleteRejectionBeforeAuditAsync(RootRegistration root, CancellationToken token)
        {
            var pending = await catalog!.ReadPendingRemoteDeleteRejectionsAsync(root.RootId, limit: 1, token: token).ConfigureAwait(false);
            if (pending.Count == 0) return;
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
                throw new PlatformNotSupportedException("Original preserving Delete recovery requires Windows 11 24H2 or later.");
            var original = pending[0]; CloudRemoteChangeBatch batch; CloudRemoteApplyOptions options;
            var streamed = await catalog.ReadRetainedRemoteBatchAsync(root.InstanceId, token).ConfigureAwait(false);
            if (streamed?.BatchId == original.Admission.BatchId)
                (batch, options) = MirrorPulseRetainedRemoteBatchCoordinator.ReadOriginalWithPolicy(streamed);
            else
            {
                var store = new MirrorPulseCatalogRemotePollPendingStore(catalog);
                var poll = await store.LoadAsync(root, token).ConfigureAwait(false);
                if (poll is null && router!.Registrations.Count(value => value.InstanceId == root.InstanceId) == 1)
                    poll = await store.LoadAsync(root.InstanceId, token).ConfigureAwait(false);
                if (poll is null || poll.BatchId != original.Admission.BatchId)
                    throw new InvalidDataException("The received preserving Delete lost its actual original incoming or polling header.");
                batch = MirrorPulseActiveRemotePoller.RestoreOriginalBatch(root.InstanceId, root, poll);
                options = MirrorPulseRemoteDeleteRejectionCoordinator.OriginalOptions(original.Admission);
            }
            var projector = conflicts is null || notifications is null ? null : new MirrorPulseRemoteConflictProjector(fileSystem, catalog, conflicts, notifications);
            await new MirrorPulseRemoteDeleteRejectionCoordinator(fileSystem, state, catalog, router!, _namespaceExecution!, _namespaceActor!)
                .RecoverBeforeAuditAsync(root, original, batch, options, projector, token).ConfigureAwait(false);
            if ((await catalog.ReadPendingRemoteDeleteRejectionsAsync(root.RootId, limit: 1, token: token).ConfigureAwait(false)).Count != 0)
                throw new IOException("Another bounded received Delete rejection remains before the current namespace audit.");
        }

        private async ValueTask RecoverRemoteDeleteBeforeAuditAsync(RootRegistration root, CancellationToken token)
        {
            var pending = await catalog!.ReadPendingRemoteDeleteResolutionsAsync(root.RootId, limit: 1, token: token).ConfigureAwait(false);
            if (pending.Count == 0) return;
            var intent = pending[0].Plan.Decision;
            try
            {
                _ = await (_remoteConflictActions ?? throw new InvalidOperationException("The protected remote conflict service has not started."))
                    .ApplyAsync(intent.CommandId, intent.Conflict, intent.Action, cancellationToken: token).ConfigureAwait(false);
            }
            catch (KeyNotFoundException error)
            {
                throw new InvalidDataException("The admitted remote deletion requires its original SDK outcome before startup can continue.", error);
            }
            if ((await catalog.ReadPendingRemoteDeleteResolutionsAsync(root.RootId, limit: 1, token: token).ConfigureAwait(false)).Count != 0)
                throw new IOException("The root still has a bounded explicit Delete recovery page before its current audit.");
        }

        private async Task StartLibraryAsync(CancellationToken cancellationToken)
        {
            if (namespaceWork is not null && provider is MirrorPulseDemandProvider demand)
            {
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
                    throw new PlatformNotSupportedException("Protected source population requires Windows 11 24H2 or later.");
                RequireImportBoundary();
                demand.NamespacePublisher = new(() => fileSystem, catalog!, router!, _namespaceExecution!, _namespaceActor!);
            }
            if (_namespaceExecution is not null)
            {
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
                    throw new PlatformNotSupportedException("Host namespace execution requires Windows 11 24H2 or later.");
                await MirrorPulseNamespaceRuntimeStartup.StartAsync(fileSystem, _namespaceExecution, cancellationToken).ConfigureAwait(false);
            }
            else
                await fileSystem.StartAsync(cancellationToken).ConfigureAwait(false);
        }

        private async Task StartLibraryServicesAsync(CancellationToken cancellationToken, IMirrorPulseInstanceScheduler? admittedInstances = null)
        {
            if (catalog is not null && router is not null)
            {
                _rootRenames = new(catalog, _scheduler, (operation, token) => WithCurrentLibraryAsync(
                    current => new MirrorPulseManagedRootRenameRecoveryRouter(fileSystem, state, catalog, router, _namespaceExecution, _namespaceActor).RecoverAsync(operation, current), token));
                // Recover original namespace evidence before upload dispatch starts.
                // Incomplete and legacy records keep their per-root durable fence.
                var restoration = admittedInstances is null ? _rootRenames : new MirrorPulseManagedRootRenameService(catalog, admittedInstances,
                    (operation, token) => new MirrorPulseManagedRootRenameRecoveryRouter(fileSystem, state, catalog, router, _namespaceExecution, _namespaceActor).RecoverAsync(operation, token));
                RootRenameRecoveryResults = await restoration.RestorePendingAsync(cancellationToken).ConfigureAwait(false);
            }
            if (catalog is not null && conflicts is not null && notifications is not null)
                await new MirrorPulseRemoteConflictProjector(fileSystem, catalog, conflicts, notifications)
                    .RestoreAsync(cancellationToken).ConfigureAwait(false);
            bool ordinaryUploads = uploads is not null && stats is not null && router is not null &&
                catalog is not null && mayDispatch is not null;
            if (ordinaryUploads || transfers is not null && router is not null && catalog is not null && mayDispatch is not null)
            {
                // Transfer-only sessions also observe the actual native journal before admission.
                // The pump and controlled transfers share this one running public feed.
                var feed = fileSystem.CreateLocalChangeFeed(); _transferJournal = feed;
                _ownsTransferJournal = !feed.IsStarted;
                if (_ownsTransferJournal) await feed.StartAsync(cancellationToken).ConfigureAwait(false);
                transferJournalReady?.Invoke(feed);
                transferJournalOwnerReady?.Invoke(fileSystem, state);
                if (_namespaceExecution is not null && _namespaceActor is not null && namespaceWork is not null)
                {
                    if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
                        throw new PlatformNotSupportedException("Retired source observation settlement requires Windows 11 24H2 or later.");
                    _rootLabelJournalRecovery = new MirrorPulseRootLabelJournalRecovery(catalog!, _namespaceActor,
                        (id, stop) =>
                        {
                            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
                                throw new PlatformNotSupportedException("Protected root ACK replay requires Windows 11 24H2 or later.");
                            return _namespaceExecution.RunNormalUserOperationAsync(async () =>
                                await feed.AcknowledgeAsync([new CloudLocalChangeAcknowledgement(id, null)], stop).ConfigureAwait(false));
                        });
                    _retiredSourceObservations = new MirrorPulseRetiredTransferObservationHandler(fileSystem, feed, state, catalog!, router!,
                        _namespaceExecution, _namespaceActor, namespaceWork, mayDispatch!);
                }
                transferJournalSourceReady?.Invoke(new MirrorPulseJournalUploadSource(feed, router!, catalog!, mayDispatch!,
                    namespaceWork: namespaceWork, retiredSources: _retiredSourceObservations, rootLabelJournal: _rootLabelJournalRecovery));
            }
            if (ordinaryUploads)
            {
                CloudLocalChangeFeed feed = _transferJournal ?? throw new InvalidOperationException("The Host journal did not start.");
                MirrorPulseRootLabelJournalAdmission? rootAdmission = null;
                if (_rootLabelJournalRecovery is not null && _namespaceExecution is not null && _namespaceActor is not null &&
                    _permissions is not null && namespaceWork is not null)
                {
                    if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
                        throw new PlatformNotSupportedException("Protected root metadata admission requires Windows 11 24H2 or later.");
                    rootAdmission = new(fileSystem, catalog!, router!, _namespaceExecution, _namespaceActor, _permissions,
                        namespaceWork, _rootLabelJournalRecovery, () => _startupProtection);
                }
                var completion = new MirrorPulseJournalUploadCompletion(
                    feed, state, new BackoffPolicy(TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(5)));
                _conflictActions = new MirrorPulseUploadConflictActions(catalog!, state, feed,
                    new BackoffPolicy(TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(5)),
                    new MirrorPulseStoragePaths(syncRootPath, dataRootPath), router!, mutations, conflicts, _scheduler,
                    fileSystem, _namespaceActor, _namespaceExecution, namespaceWork, stats, mayDispatch, notifications,
                    uploads as IMirrorPulseWorkerRangeTransport, uploads as IMirrorPulseWorkerDirectoryPageSource);
                _uploadPump = new MirrorPulseJournalUploadPump(feed, router!, catalog!, uploads!, stats!, state,
                    syncRootPath, dataRootPath, mayDispatch!, completion, conflicts, notifications, mutations,
                    uploads as IMirrorPulseWorkerRangeTransport, uploads as IMirrorPulseWorkerDirectoryPageSource, fileSystem, _scheduler,
                    _namespaceActor, _namespaceExecution, namespaceWork, _conflictActions, _retiredSourceObservations, _rootLabelJournalRecovery, rootAdmission)
                {
                    HydrationSource = provider as MirrorPulseDemandProvider,
                    ShellAvailability = (path, pin, stop) => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)
                        ? ChangeAvailabilityCoreAsync(path, pin, static () => { }, true, stop)
                        : ValueTask.CompletedTask
                };
                if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) && initializeNamespaceOnStart &&
                    namespaceWork is not null && _namespaceExecution is not null && _namespaceActor is not null && _permissions is not null)
                    _uploadPump.UseClosedDirectoryMoveRecovery(RecoverClosedJournalDirectoryMoveAsync);
                if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) && _namespaceExecution is not null)
                    _remoteVersionRefresh = new(catalog!, router!, async (request, stop) =>
                    {
                        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)) throw new PlatformNotSupportedException();
                        return await _namespaceExecution.RunNormalUserOperationAsync(async () =>
                            await stats!.StatAsync(request, stop).ConfigureAwait(false)).ConfigureAwait(false);
                    }, mayDispatch!, namespaceWork, (observed, stop) =>
                        MirrorPulseConflictRemoteObservationProjection.PublishAsync(catalog!, observed, conflicts, notifications, stop));
                // The live feed has no observations for edits made while the Host was
                // stopped. Drain original operations first, then use the existing
                // identity and revision checks. Disabled roots wait for admission.
                if (initializeNamespaceOnStart)
                {
                    var requested = await catalog!.ReadDeferredRescanRootsAsync(cancellationToken).ConfigureAwait(false);
                    foreach (var root in router!.Registrations)
                    {
                        if (!requested.Contains(root.RootId))
                            await catalog.RequireRootRescanAsync(root.RootId, cancellationToken).ConfigureAwait(false);
                    }
                }
                await _uploadPump.StartAsync(cancellationToken).ConfigureAwait(false);
            }

            if (catalog is not null && conflicts is not null)
            {
                Func<MirrorPulseRemoteConflictActionIntent, CancellationToken, ValueTask<CloudRemoteApplyEntryStatus>>? resolveOwned = null;
                if (router is not null && _namespaceExecution is not null && _namespaceActor is not null)
                {
                    if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
                        throw new PlatformNotSupportedException("Protected remote conflict decisions require Windows 11 24H2 or later.");
                    resolveOwned = new MirrorPulseRemoteDeleteResolutionCoordinator(fileSystem, state, catalog, router,
                        _namespaceExecution, _namespaceActor).ResolveAsync;
                }
                _remoteConflictActions = MirrorPulseRemoteConflictActions.For(fileSystem,
                    new MirrorPulseConflictCopyStore(new MirrorPulseStoragePaths(syncRootPath, dataRootPath)),
                    catalog, conflicts, resolveOwned);
            }
        }

        public async ValueTask<MirrorPulseManagedRootRenameRecovery> RecoverManagedRootRenameAsync(
            Guid operationId, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            var service = _rootRenames ?? throw new NotSupportedException("The managed root recovery service is unavailable.");
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _admissionShutdown.Token);
            var intent = (await catalog!.ReadManagedRootRenameHistoryAsync(operationId, stop.Token).ConfigureAwait(false))?.Intent
                ?? throw new FileNotFoundException("The root rename history is not registered.");
            await using var admission = namespaceWork is null ? null : await namespaceWork.EnterPendingOperationAsync(intent.RootId, stop.Token).ConfigureAwait(false);
            return await service.RecoverAsync(operationId, stop.Token).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask<MirrorPulseRootRenameHistory> PrepareManagedRootRenameAsync(RootId rootId, string label,
            CancellationToken requestCancellation)
        {
            if (router is null || catalog is null || namespaceWork is null || _namespaceExecution is null ||
                _namespaceActor is null || _permissions is null || _startupProtection is null)
                throw new NotSupportedException("Managed root rename requires the current protected Host namespace boundary.");
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            if (rootId.Value == Guid.Empty) throw new ArgumentException("A stable root ID is required.", nameof(rootId));
            ArgumentException.ThrowIfNullOrWhiteSpace(label);
            var root = (await catalog.ReadAdapterTopologyAsync(requestCancellation).ConfigureAwait(false)).Roots.Single(item => item.RootId == rootId);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(requestCancellation, _admissionShutdown.Token);
            await using var admission = await MirrorPulseRootLabelFailureDiagnostics.AtPreparationStageAsync(MirrorPulseRootLabelPreparationStage.RootWorkDrain,
                () => namespaceWork.WaitForRecoveryAsync([rootId], stop.Token)).ConfigureAwait(false);
            return await MirrorPulseRootLabelFailureDiagnostics.AtPreparationStageAsync(MirrorPulseRootLabelPreparationStage.InstanceLibrary,
                () => WithInstanceLibraryAsync(root.InstanceId, async token =>
            {
                var coordinator = new MirrorPulseManagedRootRenameCoordinator(fileSystem, catalog, router);
                if (await catalog.ReadManagedRootRenameAsync(rootId, token).ConfigureAwait(false) is { IsPending: true })
                    return await MirrorPulseRootLabelFailureDiagnostics.AtPreparationStageAsync(MirrorPulseRootLabelPreparationStage.OriginalOwnership,
                        () => coordinator.PrepareAsync(rootId, label, token)).ConfigureAwait(false);
                var anchor = RequireCurrentStartupAnchor();
                var anchorMember = await catalog.ReadNamespaceMemberByBindingAsync(anchor.Original.LocalObject, token).ConfigureAwait(false)
                    ?? throw new InvalidDataException("Root preparation lost its live sync-root anchor.");
                var audit = await MirrorPulseRootLabelFailureDiagnostics.AtPreparationStageAsync(MirrorPulseRootLabelPreparationStage.CurrentTreeAudit,
                    () => new MirrorPulseNamespaceCurrentTreeAuditCoordinator(fileSystem, catalog, router, _namespaceExecution,
                        _namespaceActor, _permissions).AuditRootAsync(anchorMember.MemberId, anchor, rootId, token)).ConfigureAwait(false);
                if (audit.Inventory.FencedRoots.Count != 0 || _startupProtection != anchor)
                    throw new InvalidOperationException("New root preparation requires its current unfenced Host audit.");
                MirrorPulseRootRenameHistory prepared = null!;
                // This captures read-only public proof. First native execution still
                // requires a separately sealed whole-tree admission under the actor.
                try
                {
                    _ = await MirrorPulseRootLabelFailureDiagnostics.AtPreparationStageAsync(MirrorPulseRootLabelPreparationStage.PublicProof, async () =>
                    {
                        await _namespaceExecution.RunNamespaceOperationAsync(async () =>
                            prepared = await coordinator.PrepareAsync(rootId, label, token).ConfigureAwait(false)).ConfigureAwait(false);
                        return true;
                    }).ConfigureAwait(false);
                }
                catch (MirrorPulseRootLabelPendingRemoteBatchException) when (root.State == RootRegistrationState.Active &&
                    _startupProtection == anchor && router.FindRegistration(rootId) == root && audit.RoleSid == _namespaceExecution.RoleSid.Value)
                {
                    // No Label admission or native move occurred. The original batch
                    // can settle under the fresh, unfenced current-tree observation.
                    admission.CompleteAfterFreshAudit();
                    throw;
                }
                return prepared;
            }, stop.Token)).ConfigureAwait(false);
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask<MirrorPulseManagedRootRenameExecution> ExecuteManagedRootRenameAsync(Guid operationId,
            CancellationToken cancellationToken)
        {
            if (operationId == Guid.Empty) throw new ArgumentException("The original Label operation is required.", nameof(operationId));
            if (router is null || catalog is null || namespaceWork is null || _namespaceExecution is null ||
                _namespaceActor is null || _permissions is null || _startupProtection is null)
                throw new NotSupportedException("Root execution requires the current protected Host namespace boundary.");
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _admissionShutdown.Token);
            var history = await catalog.ReadManagedRootRenameHistoryAsync(operationId, stop.Token).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The original Label preparation is missing.");
            if (history.Intent.Phase == MirrorPulseRootRenamePhase.Cancelled)
                throw new InvalidOperationException("A cancelled Label operation cannot execute.");
            var root = router.FindRegistration(history.Intent.RootId)
                ?? throw new InvalidOperationException("The original Label root is no longer configured.");
            MirrorPulseManagedRootRenameExecution result;
            // Do not own instance/library serialization while earlier work drains.
            await using (var drained = await MirrorPulseRootLabelExecutionFailureDiagnostics.AtStageAsync(MirrorPulseRootLabelExecutionStage.RootWorkDrain, () => namespaceWork.WaitForRecoveryAsync([root.RootId], stop.Token)).ConfigureAwait(false))
            {
                result = await MirrorPulseRootLabelExecutionFailureDiagnostics.AtStageAsync(MirrorPulseRootLabelExecutionStage.InstanceLibrary, () => WithAdmittedInstanceLibraryAsync(root.InstanceId, async (instances, token) =>
                {
                    var anchor = RequireCurrentStartupAnchor();
                    var moves = new MirrorPulseNamespaceMemberMoveCoordinator(fileSystem, state, catalog, router, _namespaceExecution, _namespaceActor);
                    bool recoveredPreparation = false;
                    if (history.Intent.Phase == MirrorPulseRootRenamePhase.Prepared &&
                        await catalog.ReadNamespaceMemberMoveAsync(operationId, token).ConfigureAwait(false) is null)
                    {
                        var tree = await catalog.ReadRootLabelCancellationTreeAsync(operationId, token).ConfigureAwait(false);
                        if (tree.RecoveryOwner is not null || tree.Members.Any(member => member.Context.Protection.RoleSid != _namespaceExecution.RoleSid.Value))
                        {
                            await new MirrorPulseRootLabelCancellationRecoveryCoordinator(fileSystem, catalog, router, _namespaceExecution,
                                _namespaceActor, instances, _permissions).ReplayAsync(operationId, true, token).ConfigureAwait(false);
                            recoveredPreparation = true;
                        }
                    }
                    _ = await MirrorPulseRootLabelExecutionFailureDiagnostics.AtStageAsync(MirrorPulseRootLabelExecutionStage.SubtreePreparation, () => moves.PrepareRootLabelAsync(operationId, token)).ConfigureAwait(false);
                    _ = await MirrorPulseRootLabelExecutionFailureDiagnostics.AtStageAsync(MirrorPulseRootLabelExecutionStage.OriginalExecution, () => moves.ExecuteRootLabelAsync(operationId, token)).ConfigureAwait(false);
                    // The original native move has settled. Finish its current-role audit
                    // even if the Control request expires. Host shutdown still cancels the audit.
                    CancellationToken durable = _admissionShutdown.Token;
                    var completed = await catalog.ReadManagedRootRenameHistoryAsync(operationId, durable).ConfigureAwait(false)
                        ?? throw new InvalidDataException("Root execution lost its original Label receipt.");
                    var subtree = await catalog.ReadNamespaceDirectoryMoveCompletionAsync(operationId, durable).ConfigureAwait(false)
                        ?? throw new InvalidDataException("Root execution lost its original complete subtree receipt.");
                    if (completed.Intent.Phase != MirrorPulseRootRenamePhase.Completed || _startupProtection != anchor)
                        throw new InvalidOperationException("Root execution requires atomic Label settlement and this Host's current guard.");
                    var member = await catalog.ReadNamespaceMemberByBindingAsync(anchor.Original.LocalObject, durable).ConfigureAwait(false)
                        ?? throw new InvalidDataException("Root execution lost its current registered sync-root anchor.");
                    var initialization = (await catalog.ReadPendingNamespaceInitializationsAsync(durable).ConfigureAwait(false))
                        .SingleOrDefault(pending => pending.Intent.RootLabelCancellation?.RootLabelOperationId == operationId);
                    var auditAnchor = anchor;
                    if (initialization is not null && !recoveredPreparation)
                    {
                        await using var restored = await new MirrorPulseNamespaceCurrentTreeRecoveryCoordinator(fileSystem, catalog, router,
                            _namespaceExecution, _namespaceActor, instances, _permissions)
                            .RecoverRootAsync(initialization.Intent.OperationId, root.RootId, durable).ConfigureAwait(false);
                        auditAnchor = restored.TransferAnchor();
                        var prior = _scopedAnchorProtection;
                        _scopedAnchorProtection = auditAnchor;
                        if (prior is not null) await prior.DisposeAsync().ConfigureAwait(false);
                    }
                    string currentName = string.Empty;
                    _ = await MirrorPulseRootLabelExecutionFailureDiagnostics.AtStageAsync(MirrorPulseRootLabelExecutionStage.CurrentTreeAudit, async () =>
                    {
                        await new MirrorPulseNamespaceCurrentTreeAuditCoordinator(fileSystem, catalog, router, _namespaceExecution, _namespaceActor, _permissions)
                            .AuditRetainedRootAsync(member.MemberId, auditAnchor, root.RootId, async (audit, auditToken) =>
                            {
                                _namespaceActor.AssertAccess();
                                var current = router.FindRegistration(root.RootId) ?? throw new InvalidOperationException("The executed root lost its current route.");
                                if (_startupProtection != anchor || audit.RoleSid != _namespaceExecution.RoleSid.Value)
                                    throw new InvalidOperationException("Executed-root readmission requires its current protected Host owner.");
                                if (initialization is not null && recoveredPreparation)
                                    await catalog.CompleteNamespaceCurrentInitializationAsync(initialization.Intent.OperationId,
                                        audit.Inventory, audit.ObservedAt, auditToken).ConfigureAwait(false);
                                else if (audit.Inventory.FencedRoots.Count != 0)
                                    throw new InvalidOperationException("Executed-root readmission requires its fresh current unfenced audit.");
                                if ((await catalog.ReadNamespaceDispatchFencedRootsAsync(auditToken).ConfigureAwait(false)).Contains(root.RootId))
                                    throw new InvalidOperationException("An unresolved operation still owns the executed root.");
                                currentName = current.DirectoryName;
                                if (current.State == RootRegistrationState.Active) drained.CompleteAfterFreshAudit();
                            }, durable).ConfigureAwait(false);
                        return true;
                    }).ConfigureAwait(false);
                    // Notification acceptance belongs to the ordinary pump after this
                    // work scope exits. Waiting for its ACK here would drain ourselves.
                    return new MirrorPulseManagedRootRenameExecution(completed.Intent, currentName, subtree.Entries.Count, true, false);
                }, stop.Token)).ConfigureAwait(false);
            }
            return result with { NamespaceReady = namespaceWork.IsAdmitted(root.RootId) };
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask<MirrorPulseManagedRootRenameCancellation> CancelManagedRootRenameAsync(Guid operationId,
            CancellationToken cancellationToken)
        {
            if (operationId == Guid.Empty) throw new ArgumentException("The original Label operation is required.", nameof(operationId));
            if (router is null || catalog is null || namespaceWork is null || _namespaceExecution is null ||
                _namespaceActor is null || _permissions is null || _startupProtection is null)
                throw new NotSupportedException("Root cancellation requires the current protected Host namespace boundary.");
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _admissionShutdown.Token);
            var original = await catalog.ReadManagedRootRenameHistoryAsync(operationId, stop.Token).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The original Label preparation is missing.");
            var root = router.FindRegistration(original.Intent.RootId)
                ?? throw new InvalidOperationException("The original Label root is no longer configured.");
            MirrorPulseManagedRootRenameCancellation result;
            await using (var drained = await MirrorPulseRootLabelCancellationFailureDiagnostics.AtStageAsync(MirrorPulseRootLabelCancellationStage.RootWorkDrain,
                () => namespaceWork.WaitForRecoveryAsync([root.RootId], stop.Token)).ConfigureAwait(false))
            {
                result = await MirrorPulseRootLabelCancellationFailureDiagnostics.AtStageAsync(MirrorPulseRootLabelCancellationStage.InstanceLibrary,
                    () => WithAdmittedInstanceLibraryAsync(root.InstanceId, async (instances, token) =>
                {
                    var startupAnchor = RequireCurrentStartupAnchor();
                    var moves = new MirrorPulseNamespaceMemberMoveCoordinator(fileSystem, state, catalog, router, _namespaceExecution, _namespaceActor);
                    // Unsealed public preparations have their own guarded cancellation
                    // evidence. Never manufacture a move admission just to cancel one.
                    bool unsealed = await catalog.ReadNamespaceMemberMoveAsync(operationId, token).ConfigureAwait(false) is null;
                    if (unsealed)
                        _ = await MirrorPulseRootLabelCancellationFailureDiagnostics.AtStageAsync(MirrorPulseRootLabelCancellationStage.PendingPermissionRecovery, async () =>
                        {
                            await new MirrorPulseRootLabelCancellationRecoveryCoordinator(fileSystem, catalog, router, _namespaceExecution,
                                _namespaceActor, instances, _permissions).ReplayAsync(operationId, token).ConfigureAwait(false);
                            return true;
                        }).ConfigureAwait(false);
                    var cancellation = await MirrorPulseRootLabelCancellationFailureDiagnostics.AtStageAsync(MirrorPulseRootLabelCancellationStage.OriginalCancellation,
                        async () => unsealed
                            ? (await moves.CancelUnsealedRootLabelAsync(operationId, token).ConfigureAwait(false)).Observation
                            : await moves.CancelRootLabelAsync(operationId, token).ConfigureAwait(false)).ConfigureAwait(false);
                    var cancelled = await catalog.ReadManagedRootRenameHistoryAsync(operationId, token).ConfigureAwait(false)
                        ?? throw new InvalidDataException("Cancellation lost its original Label receipt.");
                    if (cancelled.Intent.Phase != MirrorPulseRootRenamePhase.Cancelled ||
                        cancelled.Intent.CancellationOperationId != operationId && cancelled.Intent.UnsealedCancellationOperationId != operationId)
                        throw new InvalidDataException("Cancellation requires the original atomic Label receipt.");
                    router.ReplaceRegistrations((await catalog.ReadAdapterTopologyAsync(token).ConfigureAwait(false)).Roots,
                        await catalog.ReadManagedRootNamesAsync(token).ConfigureAwait(false));
                    var anchorMember = await catalog.ReadNamespaceMemberByBindingAsync(startupAnchor.Original.LocalObject, token).ConfigureAwait(false)
                        ?? throw new InvalidDataException("Cancellation lost its current registered sync-root anchor.");
                    // Original cancellation settles its own owner. Current-role recovery
                    // must inspect durable fences before requiring an already recovered tree.
                    var fences = await catalog.ReadNamespaceDispatchFencedRootsAsync(token).ConfigureAwait(false);
                    var current = router.FindRegistration(root.RootId) ?? throw new InvalidOperationException("The cancelled root lost its current route.");
                    Guid recoveryOperationId = Guid.NewGuid();
                    bool dedicatedCancellationInitializer = false;
                    if (unsealed && await catalog.ReadUnsealedRootLabelCancellationAsync(operationId, token).ConfigureAwait(false) is { RecoveryOwner: { } owner })
                    {
                        var status = await catalog.ReadNamespaceInitializationStatusAsync(owner.InitializationOperationId, token).ConfigureAwait(false);
                        if (status.Completion is null && status.Intent.RootLabelCancellation is { } purpose &&
                            purpose.RootLabelOperationId == operationId && status.Intent.Roots[0].RootId == root.RootId)
                        {
                            recoveryOperationId = status.Intent.OperationId;
                            dedicatedCancellationInitializer = true;
                        }
                    }
                    if (fences.Contains(root.RootId) && !dedicatedCancellationInitializer)
                        return new MirrorPulseManagedRootRenameCancellation(cancelled.Intent, cancellation.VerifiedAt,
                            current.DirectoryName, cancellation.Members.Count, false, false);
                    // Historical cancellation grants no current native authority. Its guards
                    // have expired; recover and audit today's graph through a new operation.
                    var recovery = new MirrorPulseNamespaceCurrentTreeRecoveryCoordinator(fileSystem, catalog, router,
                        _namespaceExecution, _namespaceActor, instances, _permissions);
                    await using var restored = await MirrorPulseRootLabelCancellationFailureDiagnostics.AtStageAsync(MirrorPulseRootLabelCancellationStage.CurrentTreeRecovery,
                        async () => await recovery.RecoverRootAsync(recoveryOperationId, root.RootId, token).ConfigureAwait(false)).ConfigureAwait(false);
                    var freshAnchor = restored.TransferAnchor();
                    var prior = _scopedAnchorProtection; _scopedAnchorProtection = freshAnchor;
                    if (prior is not null) await prior.DisposeAsync().ConfigureAwait(false);
                    _ = await MirrorPulseRootLabelCancellationFailureDiagnostics.AtStageAsync(MirrorPulseRootLabelCancellationStage.CurrentTreeAudit, async () =>
                    {
                        await new MirrorPulseNamespaceCurrentTreeAuditCoordinator(fileSystem, catalog, router, _namespaceExecution, _namespaceActor, _permissions)
                            .AuditRetainedRootAsync(anchorMember.MemberId, freshAnchor, root.RootId, (audit, _) =>
                            {
                                _namespaceActor.AssertAccess();
                                current = router.FindRegistration(root.RootId) ?? throw new InvalidOperationException("The cancelled root lost its current route.");
                                if (_startupProtection != startupAnchor || audit.Inventory.FencedRoots.Count != 0 || audit.RoleSid != _namespaceExecution.RoleSid.Value)
                                    throw new InvalidOperationException("Cancelled-root readmission requires a fresh current unfenced audit.");
                                if (current.State == RootRegistrationState.Active) drained.CompleteAfterFreshAudit();
                                return Task.CompletedTask;
                            }, token).ConfigureAwait(false);
                        return true;
                    }).ConfigureAwait(false);
                    return new MirrorPulseManagedRootRenameCancellation(cancelled.Intent, cancellation.VerifiedAt,
                        current.DirectoryName, cancellation.Members.Count, true, false);
                }, stop.Token)).ConfigureAwait(false);
            }
            return result with { NamespaceReady = namespaceWork.IsAdmitted(root.RootId) };
        }

        [SupportedOSPlatform("windows10.0.26100")]
        public async ValueTask<MirrorPulseCoalescedConflictRemoteObservation?> RefreshConflictVersionAsync(Guid commandId, Guid conflictId,
            CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            var service = _remoteVersionRefresh ?? throw new NotSupportedException("The explicit conflict version service has not started.");
            var completed = await service.ReadCompletedAsync(commandId, conflictId, cancellationToken).ConfigureAwait(false);
            if (completed is not null) return completed;
            using var admission = await service.RetainAsync(conflictId, cancellationToken).ConfigureAwait(false);
            return await WithInstanceLibraryAsync(admission.Target.InstanceId, token =>
            {
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)) throw new PlatformNotSupportedException();
                return (_remoteVersionRefresh ?? throw new InvalidOperationException("The current explicit version service has not started."))
                    .ExecuteAdmittedAsync(admission, commandId, token);
            }, cancellationToken).ConfigureAwait(false);
        }

        public async ValueTask<MirrorPulseConflictResolution> ApplyUploadConflictAsync(
            Guid conflictId,
            MirrorPulseConflictAction action,
            ConflictRequestIntent? intent, CancellationToken cancellationToken)
        {
            return await MirrorPulseConflictCommandDiagnostics.AtStageAsync(MirrorPulseConflictCommandStage.Admission, async () =>
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
                var service = _conflictActions ?? throw new InvalidOperationException("The upload conflict action service has not started.");
                await using var admission = await service.RetainRootAsync(conflictId, action, cancellationToken).ConfigureAwait(false);
                return await MirrorPulseUploadConflictActions.RetryKeepRemoteProtectionLossAsync(() =>
                    WithInstanceLibraryAsync(admission.Conflict.InstanceId, token =>
                        (_conflictActions ?? throw new InvalidOperationException("The upload conflict action service has not started."))
                            .ApplyRetainedAsync(admission, action, intent, token), cancellationToken)).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }

        public async ValueTask<MirrorPulseRemoteDeleteResolution> RecoverRemoteDeleteResolutionAsync(Guid commandId, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
                throw new PlatformNotSupportedException("Protected remote deletion recovery requires Windows 11 24H2 or later.");
            RequireImportBoundary();
            var retained = await catalog!.ReadRemoteDeleteResolutionAsync(commandId, cancellationToken).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The original explicit Delete command is not registered.");
            var intent = retained.Plan.Decision;
            var root = retained.Plan.Entries[0].Original.Context.Member.RootId!.Value;
            await using var admission = namespaceWork is null ? null : await namespaceWork.EnterPendingOperationAsync(root, cancellationToken).ConfigureAwait(false);
            return await WithInstanceLibraryAsync(intent.Conflict.InstanceId, async token =>
            {
                try
                {
                    _ = await (_remoteConflictActions ?? throw new InvalidOperationException("The remote conflict action service has not started."))
                        .ApplyAsync(intent.CommandId, intent.Conflict, intent.Action, cancellationToken: token).ConfigureAwait(false);
                }
                catch (MirrorPulseRemoteTreeSettlementPendingException pending) when (pending.OperationId == commandId)
                {
                    // One actual member page committed; return its retained progress to the caller.
                }
                return await catalog.ReadRemoteDeleteResolutionAsync(commandId, token).ConfigureAwait(false)
                    ?? throw new InvalidDataException("The continued explicit Delete lost its original command.");
            }, cancellationToken).ConfigureAwait(false);
        }

        public async ValueTask<MirrorPulseNamespaceRemoteUpdate> RecoverRemoteUpdateAsync(Guid operationId, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
                throw new PlatformNotSupportedException("Protected remote update recovery requires Windows 11 24H2 or later.");
            RequireImportBoundary();
            var retained = await catalog!.ReadNamespaceRemoteUpdateAsync(operationId, cancellationToken).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The original remote update operation is not registered.");
            if (retained.Outcome is not null || retained.StartedAt is null) return retained;
            var root = retained.Plan.Child.Context.Member.RootId!.Value;
            await using var admission = namespaceWork is null ? null : await namespaceWork.EnterPendingOperationAsync(root, cancellationToken).ConfigureAwait(false);
            return await WithInstanceLibraryAsync(retained.Plan.InstanceId, async token =>
            {
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
                    throw new PlatformNotSupportedException("Protected remote update recovery requires Windows 11 24H2 or later.");
                var projector = conflicts is null || notifications is null ? null :
                    new MirrorPulseRemoteConflictProjector(fileSystem, catalog, conflicts, notifications);
                await new MirrorPulseRemoteUpdateCoordinator(fileSystem, state, catalog, router!, _namespaceExecution!, _namespaceActor!)
                    .SettleRecordedAsync(retained, projector, token).ConfigureAwait(false);
                return await catalog.ReadNamespaceRemoteUpdateAsync(operationId, token).ConfigureAwait(false)
                    ?? throw new InvalidDataException("The recovered remote update lost its original operation.");
            }, cancellationToken).ConfigureAwait(false);
        }

        public ValueTask<UploadConflictEvidence> ReadUploadEvidenceAsync(MirrorPulseConflictRecord conflict,
            MirrorPulseJournalCoalescingPlan? group, CancellationToken token) =>
            WithInstanceLibraryAsync(conflict.InstanceId, stop =>
                _conflictActions?.ReadEvidenceAsync(conflict, group, stop) ?? ValueTask.FromResult(default(UploadConflictEvidence)), token);

        public ValueTask<(bool CanDismiss, bool CanApplyDelete, bool CanCopyRemote)> ReadRemoteChoicesAsync(
            MirrorPulseConflictRecord conflict, CancellationToken token) =>
            WithInstanceLibraryAsync<(bool, bool, bool)>(conflict.InstanceId, async stop =>
            {
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) || _namespaceExecution is null ||
                    router is null || mayDispatch?.Invoke(conflict.InstanceId) != true) return (false, false, false);
                var record = await _namespaceExecution.RunNormalUserOperationAsync(async () =>
                    await fileSystem.GetRemoteConflictAsync(conflict.ConflictId, stop).ConfigureAwait(false)).ConfigureAwait(false);
                if (record is null) return (false, false, false);
                MirrorPulseRemoteDeleteResolutionCoordinator.RequireOriginalEpoch(conflict, record.ConflictId, record.Conflict);
                var change = record.Conflict.Change;
                return (true, change.Kind == CloudRemoteChangeKind.Delete,
                    change.Kind is CloudRemoteChangeKind.FileUpsert or CloudRemoteChangeKind.MetadataUpdate &&
                    change.ItemKind == CloudItemKind.File && change.ItemId.HasValue &&
                    !string.IsNullOrWhiteSpace(conflict.RemoteRevision) && stats is not null &&
                    uploads is IMirrorPulseWorkerRangeTransport and IMirrorPulseWorkerDirectoryPageSource);
            }, token);

        private async Task<MirrorPulseRemoteConflictActionOutcome> PreserveRemoteWinnerCopyAsync(
            MirrorPulseRemoteConflictActions actions, ConflictRequestIntent intent, CancellationToken token)
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) || _namespaceExecution is null || router is null ||
                stats is null || uploads is not IMirrorPulseWorkerRangeTransport ranges ||
                uploads is not IMirrorPulseWorkerDirectoryPageSource directories)
                throw new NotSupportedException("A remote file copy requires a routed Worker.");
            var conflict = intent.Original;
            var route = router.ResolvePath(conflict.RelativePath);
            var root = router.GetRegistration(route.InstanceId, route.RootKey);
            if (route.InstanceId != conflict.InstanceId || route.RelativePath.Length == 0 ||
                root.State != RootRegistrationState.Active || mayDispatch?.Invoke(route.InstanceId) != true)
                throw new InvalidOperationException("The original remote route is unavailable.");
            var store = new MirrorPulseConflictRemoteCopyStore(new(new MirrorPulseStoragePaths(syncRootPath, dataRootPath)), stats, ranges, directories);
            return await _namespaceExecution.RunNormalUserOperationAsync(() => actions.PreserveRemoteAndDismissAsync(intent,
                async stop =>
                {
                    if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)) throw new PlatformNotSupportedException();
                    var record = await fileSystem.GetRemoteConflictAsync(conflict.ConflictId, stop).ConfigureAwait(false)
                        ?? throw new InvalidDataException("The original remote conflict is unavailable.");
                    MirrorPulseRemoteDeleteResolutionCoordinator.RequireOriginalEpoch(conflict, record.ConflictId, record.Conflict);
                    var change = record.Conflict.Change;
                    if (change.Kind is not (CloudRemoteChangeKind.FileUpsert or CloudRemoteChangeKind.MetadataUpdate) ||
                        change.ItemKind != CloudItemKind.File || change.ItemId is not { } itemId)
                        throw new NotSupportedException("The remote decision requires an existing file version.");
                    var source = await store.CaptureSourceAsync(conflict, route.RootKey, route.RelativePath, stop).ConfigureAwait(false);
                    if (!MirrorPulsePlaceholderIdentity.IdentifiesBackendObject(root, source.RemoteId, new(itemId, change.RemoteId, change.RemoteRevision)) ||
                        change.Length is { } length && length != source.Length)
                        throw new InvalidDataException("The Worker version does not identify the original SDK file.");
                    return source;
                }, (source, stop) =>
                {
                    if (source.RootKey != route.RootKey || source.RelativePath != route.RelativePath)
                        throw new InvalidDataException("The retained remote version changed its route.");
                    return store.PreserveAsync(intent.Request.CommandId, conflict, source, stop);
                }, token)).ConfigureAwait(false);
        }

        public async ValueTask<MirrorPulseRemoteConflictActionOutcome> ApplyRemoteConflictAsync(
            Guid conflictId,
            MirrorPulseConflictAction action,
            MirrorPulseProductCatalog catalog,
            ConflictRequestIntent? intent, CancellationToken requestCancellation)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _initializationClosing) != 0, this);
            var conflict = await catalog.FindPendingConflictAsync(conflictId, requestCancellation).ConfigureAwait(false);
            if (conflict?.Source != MirrorPulseConflictSource.CfSharpRemote)
                throw new FileNotFoundException("The pending remote conflict was not found.");
            if (intent is not null && (intent.Original != conflict || intent.Request.Action != action))
                throw new InvalidDataException("The remote conflict epoch changed after command admission.");
            var originalDelete = await catalog.ReadRemoteDeleteResolutionForConflictAsync(conflictId, requestCancellation).ConfigureAwait(false);
            if (originalDelete is not null && (action != MirrorPulseConflictAction.KeepRemote || originalDelete.Plan.Decision.Conflict != conflict))
                throw new InvalidOperationException("This conflict already has an original protected Delete decision requiring its own continuation.");
            Guid commandId = originalDelete?.Plan.Decision.CommandId ?? intent?.Request.CommandId ?? Guid.NewGuid();
            if (intent is not null && intent.Request.CommandId != commandId)
                throw new ConflictChoiceBusyException();
            MirrorPulseNamespaceWorkAdmission.WorkLease? admission = null;
            IAsyncDisposable? pendingAdmission = null;
            if (namespaceWork is not null)
            {
                var route = router!.ResolvePath(conflict.RelativePath);
                if (route.InstanceId != conflict.InstanceId) throw new InvalidDataException("The conflict belongs to another routed instance.");
                var rootId = router.GetRegistration(route.InstanceId, route.RootKey).RootId;
                if (originalDelete is null)
                {
                    if (!namespaceWork.TryEnter([rootId], out admission)) throw new ConflictRootNotReadyException();
                }
                else pendingAdmission = await namespaceWork.EnterPendingOperationAsync(rootId, requestCancellation).ConfigureAwait(false);
            }
            using (admission)
            await using (pendingAdmission)
                return await WithInstanceLibraryAsync(conflict.InstanceId, async cancellationToken =>
                {
                    MirrorPulseRemoteConflictActions actions = _remoteConflictActions ?? throw new InvalidOperationException(
                        "The remote conflict action service has not started.");
                    // Reject unsupported choices before creating an SDK action receipt.
                    // An admitted Delete retains its own authority if the SDK row has gone.
                    if (originalDelete is null && action == MirrorPulseConflictAction.KeepRemote && _namespaceExecution is not null)
                    {
                        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)) throw new PlatformNotSupportedException();
                        var selected = await _namespaceExecution.RunNormalUserOperationAsync(async () =>
                            await fileSystem.GetRemoteConflictAsync(conflictId, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
                        if (selected is null) throw new InvalidDataException("The original SDK conflict is unavailable.");
                        MirrorPulseRemoteDeleteResolutionCoordinator.RequireOriginalEpoch(conflict, selected.ConflictId, selected.Conflict);
                        if (selected.Conflict.Change.Kind != CloudRemoteChangeKind.Delete)
                            throw new NotSupportedException("The requested remote change has no protected Delete program.");
                    }
                    if (action == MirrorPulseConflictAction.KeepBoth && intent?.Request.Side == MirrorPulseConflictPreservedSide.Remote)
                        return await PreserveRemoteWinnerCopyAsync(actions, intent, cancellationToken).ConfigureAwait(false);
                    if (action == MirrorPulseConflictAction.KeepBoth && _namespaceExecution is not null)
                        throw new NotSupportedException("A protected Delete cannot preserve an unverified local file.");
                    return await actions.ApplyAsync(commandId, conflict, action,
                        action == MirrorPulseConflictAction.KeepBoth
                            ? intent?.Request.Side ?? MirrorPulseConflictPreservedSide.Local
                            : null, cancellationToken: cancellationToken).ConfigureAwait(false);
                }, requestCancellation).ConfigureAwait(false);
        }

        public ValueTask<MirrorPulseCloudStatusSnapshot> ReadStatusAsync(
            IEnumerable<InstanceId> instanceIds,
            CancellationToken cancellationToken)
            => WithCurrentLibraryAsync(async token => await MirrorPulseCloudStatusReader.ReadAsync(
                state.OpenStore, instanceIds, router?.Registrations ?? [], token,
                catalog is null ? [] : await catalog.ReadRemotePreviewCandidatesAsync(token).ConfigureAwait(false))
                .ConfigureAwait(false), cancellationToken);

        public ValueTask<ReadOnlyMemory<byte>?> ReadRemotePollCursorAsync(RootRegistration root, CancellationToken token) =>
            WithCurrentLibraryAsync(stop => new MirrorPulseRemoteBatchCoordinator(fileSystem, state)
                .ReadCursorAsync(root.InstanceId, root.RootId, stop), token);

        public ValueTask<MirrorPulsePollRevision> CompareFileRevisionAsync(RootRegistration root, CloudPlaceholderIdentity identity, string path, long length, CancellationToken token) =>
            WithCurrentLibraryAsync<MirrorPulsePollRevision>(async stop =>
            {
                string relative = root.DirectoryName + "/" + path.Replace('\\', '/');
                await using var transaction = await state.OpenStore.BeginTransactionAsync(stop).ConfigureAwait(false);
                var item = await transaction.Items.GetByItemIdAsync(identity.ItemId, stop).ConfigureAwait(false);
                await transaction.RollbackAsync(stop).ConfigureAwait(false);
                if (item is not { IsTombstone: false, Kind: CloudItemKind.File }) return MirrorPulsePollRevision.ItemMissing;
                if (item.RelativePath.Replace('\\', '/') != relative || item.RemoteId != identity.RemoteId)
                    return MirrorPulsePollRevision.RouteChanged;
                if (item.RemoteRevision != identity.RemoteRevision) return MirrorPulsePollRevision.RevisionChanged;
                var snapshot = await fileSystem.GetFile(relative).InspectAsync(stop).ConfigureAwait(false);
                if (snapshot.ItemId != item.ItemId) return MirrorPulsePollRevision.SnapshotItemChanged;
                if (snapshot.LocalBinding is not { } binding) return MirrorPulsePollRevision.MissingBinding;
                if (item.LocalFileId is { } reference)
                {
                    if (snapshot.LocalFileId != reference) return MirrorPulsePollRevision.BindingChanged;
                }
                else
                {
                    // Confirmation can leave the optional file reference unset. Require the
                    // acknowledged upload for this exact volume, sync root and native object.
                    if (catalog is null || string.IsNullOrEmpty(item.RemoteRevision)) return MirrorPulsePollRevision.MissingReceipt;
                    var proof = await catalog.ReadAcknowledgedContentProofAsync(root.InstanceId, root.UniquenessKey,
                        item.ItemId, item.RemoteRevision, new MirrorPulseLocalFileBinding(binding.VolumeSerialNumber,
                            binding.SyncRootFileId, binding.LocalFileId), stop).ConfigureAwait(false);
                    if (proof is null || proof.AcceptedItemId != item.ItemId || proof.RemoteId != item.RemoteId ||
                        proof.AcceptedRevision != item.RemoteRevision || proof.Length != length)
                        return MirrorPulsePollRevision.MissingReceipt;
                }
                if (!CloudPlaceholderIdentity.TryDecode(snapshot.PlaceholderIdentity.Span, out var native) ||
                    native.ItemId != item.ItemId || native.RemoteId != item.RemoteId || native.RemoteRevision != item.RemoteRevision)
                    return MirrorPulsePollRevision.IdentityChanged;
                return snapshot.RemoteId == identity.RemoteId && snapshot.Length == length && !snapshot.IsTombstone &&
                    MirrorPulseJournalContentPolicy.IsAcceptedObservation(snapshot, root, identity.RemoteRevision)
                    ? MirrorPulsePollRevision.Confirmed : MirrorPulsePollRevision.ContentChanged;
            }, token);

        public ValueTask<IReadOnlySet<Guid>> ReadMaterializedRemoteItemsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken token) =>
            WithCurrentLibraryAsync<IReadOnlySet<Guid>>(async stop =>
            {
                var materialized = new HashSet<Guid>();
                await using var transaction = await state.OpenStore.BeginTransactionAsync(stop).ConfigureAwait(false);
                foreach (Guid itemId in itemIds)
                {
                    var item = await transaction.Items.GetByItemIdAsync(itemId, stop).ConfigureAwait(false);
                    if (item is { IsTombstone: false, LocalFileId: not null }) materialized.Add(itemId);
                }
                await transaction.RollbackAsync(stop).ConfigureAwait(false);
                return materialized;
            }, token);

        public ValueTask<MirrorPulseRemoteBatchResult> ApplyRemoteBatchAsync(
            InstanceId instanceId,
            CloudRemoteChangeBatch batch,
            MirrorPulseProductCatalog catalog,
            MirrorPulseConflictCenter center,
            MirrorPulseConflictNotificationBridge notifications,
            CloudRemoteApplyOptions? options,
            CancellationToken cancellationToken)
            => WithCurrentLibraryAsync(async token => await ApplyRetainedRemoteBatchAsync(instanceId, batch, catalog, center,
                notifications, options, token).ConfigureAwait(false), cancellationToken);

        public ValueTask<MirrorPulseRemoteBatchResult> ApplyAdapterRemoteBatchAsync(InstanceId instanceId, AdapterRemoteChangeBatch batch,
            MirrorPulseProductCatalog catalog, MirrorPulseConflictCenter center, MirrorPulseConflictNotificationBridge notifications,
            CloudRemoteApplyOptions? options, CancellationToken cancellationToken) => WithCurrentLibraryAsync(async token =>
        {
            if (router is null) throw new InvalidOperationException("Incoming projection requires current stable root routing.");
            var pending = await catalog.ReadRetainedRemoteBatchAsync(instanceId, token).ConfigureAwait(false);
            if (pending is not null && pending.BatchId != instanceId + "/" + batch.BatchId &&
                !await RetainedRemoteBatches(catalog, center, notifications).ResumeAsync(instanceId, token).ConfigureAwait(false))
                throw new InvalidOperationException("The original incoming batch must converge before another projection.");
            var projected = await new MirrorPulseAdapterRemoteBatchProjector(catalog, state.OpenStore, router, new(catalog))
                .ProjectAsync(instanceId, batch, token).ConfigureAwait(false);
            return await ApplyRetainedRemoteBatchAsync(instanceId, projected, catalog, center, notifications, options, token).ConfigureAwait(false);
        }, cancellationToken);

        public ValueTask<MirrorPulseRemoteBatchResult> ApplyAdmittedRemoteBatchAsync(InstanceId instanceId, CloudRemoteChangeBatch batch,
            MirrorPulseProductCatalog catalog, MirrorPulseConflictCenter center, MirrorPulseConflictNotificationBridge notifications,
            MirrorPulseNamespaceWorkAdmission.WorkLease admission, CloudRemoteApplyOptions? options, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(admission);
            if (router is null || namespaceWork is null)
                throw new NotSupportedException("Admitted polling requires the current Host's root-work boundary.");
            return WithCurrentLibraryAsync(token => ApplyRetainedRemoteBatchAsync(instanceId, batch, catalog, center,
                notifications, options, token, admission), cancellationToken);
        }

        private async ValueTask<MirrorPulseRemoteBatchResult> ApplyRetainedRemoteBatchAsync(InstanceId instanceId, CloudRemoteChangeBatch batch,
            MirrorPulseProductCatalog catalog, MirrorPulseConflictCenter center, MirrorPulseConflictNotificationBridge notifications,
            CloudRemoteApplyOptions? options, CancellationToken token, MirrorPulseNamespaceWorkAdmission.WorkLease? admitted = null)
        {
            if (router is null) return await ApplyRemoteBatchCoreAsync(instanceId, batch, catalog, center, notifications, options, token).ConfigureAwait(false);
            // Acquire or retain the actual batch's root work before persisting a new
            // incoming envelope. Recovery drains this scope through durable settlement.
            using var work = EnterRemoteBatchWork(instanceId, batch, admitted);
            MirrorPulseRemoteBatchResult? result = null;
            var retained = new MirrorPulseRetainedRemoteBatchCoordinator(catalog, state.OpenStore, router,
                async (instance, original, policy, stop) =>
                {
                    result = await ApplyRemoteBatchCoreAsync(instance, original, catalog, center, notifications, policy, stop,
                        original.BatchId == batch.BatchId ? work : null).ConfigureAwait(false);
                    return MirrorPulseRemotePollApplyOutcome.FromResult(result);
                });
            await retained.ApplyAsync(instanceId, batch, options ?? CloudRemoteApplyOptions.Default, token).ConfigureAwait(false);
            return result ?? throw new InvalidDataException("The incoming batch did not reach its admitted apply boundary.");
        }

        private MirrorPulseRetainedRemoteBatchCoordinator RetainedRemoteBatches(MirrorPulseProductCatalog owner,
            MirrorPulseConflictCenter center, MirrorPulseConflictNotificationBridge notifications) =>
            new(owner, state.OpenStore, router!, async (instance, batch, policy, token) =>
                MirrorPulseRemotePollApplyOutcome.FromResult(await ApplyRemoteBatchCoreAsync(instance, batch, owner, center, notifications, policy, token).ConfigureAwait(false)));

        private async ValueTask<MirrorPulseRemoteBatchResult> ApplyRemoteBatchCoreAsync(InstanceId instanceId,
            CloudRemoteChangeBatch batch, MirrorPulseProductCatalog catalog, MirrorPulseConflictCenter center,
            MirrorPulseConflictNotificationBridge notifications, CloudRemoteApplyOptions? options, CancellationToken cancellationToken,
            MirrorPulseNamespaceWorkAdmission.WorkLease? admitted = null)
        {
            using var work = EnterRemoteBatchWork(instanceId, batch, admitted);
            return await ApplyRemoteBatchContentsAsync(instanceId, batch, catalog, center, notifications, options, cancellationToken).ConfigureAwait(false);
        }

        private MirrorPulseNamespaceWorkAdmission.WorkLease? EnterRemoteBatchWork(InstanceId instanceId,
            CloudRemoteChangeBatch batch, MirrorPulseNamespaceWorkAdmission.WorkLease? admitted)
        {
            var pollingRoot = MirrorPulseRemotePollBatchScope.RequireCurrentMapping(instanceId, batch, router);
            if (namespaceWork is not null)
            {
                if (router is null) throw new InvalidOperationException("Remote namespace admission requires current root routing.");
                var affected = batch.Changes.Count == 0 ? pollingRoot is { } selected ? new[] { selected } :
                    router.Registrations.Where(root => root.InstanceId == instanceId).Select(root => root.RootId) :
                    batch.Changes.SelectMany(change => change.PreviousRelativePath is { } previous ? new[] { change.RelativePath, previous } : [change.RelativePath])
                        .Select(path =>
                        {
                            var route = router.ResolveCurrentPath(path);
                            if (route.InstanceId != instanceId) throw new InvalidDataException("The remote batch belongs to another Adapter instance.");
                            return router.GetRegistration(route.InstanceId, route.RootKey).RootId;
                        });
                return admitted is null ? namespaceWork.Enter(affected.Distinct()) : namespaceWork.Retain(admitted, affected.Distinct());
            }
            if (admitted is not null) throw new InvalidOperationException("Admitted polling requires this runtime's root-work owner.");
            return null;
        }

        private async ValueTask<MirrorPulseRemoteBatchResult> ApplyRemoteBatchContentsAsync(InstanceId instanceId,
            CloudRemoteChangeBatch batch, MirrorPulseProductCatalog catalog, MirrorPulseConflictCenter center,
            MirrorPulseConflictNotificationBridge notifications, CloudRemoteApplyOptions? options, CancellationToken cancellationToken)
        {
            var projector = new MirrorPulseRemoteConflictProjector(fileSystem, catalog, center, notifications);
            if (initializeNamespaceOnStart)
            {
                if (router is null || _namespaceExecution is null || _namespaceActor is null)
                    throw new InvalidOperationException("Managed remote batches require the complete Host namespace boundary.");
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
                    throw new PlatformNotSupportedException("Managed remote batches require Windows 11 24H2 or later.");
                await new MirrorPulseRemoteNamespaceFence(router, catalog, allowOriginalMoveRecovery: true)
                    .EnsureApplyAllowedAsync(instanceId, batch, cancellationToken).ConfigureAwait(false);
                var driver = new MirrorPulseRemoteNamespaceBatchDriver(fileSystem, state, catalog, router, _namespaceExecution, _namespaceActor);
                return await new MirrorPulseRemoteBatchCoordinator(fileSystem, state, projector, driver)
                    .ApplyAsync(instanceId, batch, options, cancellationToken).ConfigureAwait(false);
            }
            var coordinator = new MirrorPulseRemoteBatchCoordinator(fileSystem, state, projector);
            if (_namespaceActor is null) return await coordinator.ApplyAsync(instanceId, batch, options, cancellationToken).ConfigureAwait(false);
            return await _namespaceActor.RunAsync(async token =>
            {
                if (_namespaceExecution is null) return await coordinator.ApplyAsync(instanceId, batch, options, token).ConfigureAwait(false);
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
                    throw new PlatformNotSupportedException("Remote namespace execution requires Windows 11 24H2 or later.");
                MirrorPulseRemoteBatchResult result = null!;
                await _namespaceExecution.RunNamespaceOperationAsync(async () =>
                    result = await coordinator.ApplyAsync(instanceId, batch, options, token).ConfigureAwait(false)).ConfigureAwait(false);
                return result;
            }, cancellationToken).ConfigureAwait(false);
        }

        private async Task StopJournalServicesAsync()
        {
            var pump = _uploadPump; var feed = _transferJournal; bool owned = _ownsTransferJournal;
            _uploadPump = null; _remoteVersionRefresh = null; _transferJournal = null; _ownsTransferJournal = false; _retiredSourceObservations = null;
            try { if (pump is not null) await pump.DisposeAsync().ConfigureAwait(false); }
            finally { if (owned && feed is not null) await feed.DisposeAsync().ConfigureAwait(false); }
        }

        public ValueTask DisposeAsync()
        {
            lock (_disposal) return new(_disposeTask ??= DisposeCoreAsync());
        }

        private async Task DisposeCoreAsync()
        {
            Interlocked.Exchange(ref _initializationClosing, 1);
            try { await _admissionShutdown.CancelAsync().ConfigureAwait(false); }
            finally
            {
                // Stop queued recovery before taking any gate that an active recovery may need.
                if (_retainedRecovery is not null) await _retainedRecovery.DisposeAsync().ConfigureAwait(false);
                // Recovery drains roots outside the library. Cancel its queued admissions
                // and await that owner before taking the library for final native disposal.
                await _recoveryRequests.WaitAsync().ConfigureAwait(false);
                try
                {
                    await _initializationGate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        // Close every live work entry before cancellation. Library disposal can then
                        // release provider bodies while the application drain remains pending.
                        Task? workDrained = namespaceWork?.DisposeAsync().AsTask();
                        try
                        {
                            try
                            {
                                await StopJournalServicesAsync().ConfigureAwait(false);
                            }
                            finally { if (_ownsScheduler) await _scheduler.DisposeAsync().ConfigureAwait(false); }
                        }
                        finally
                        {
                            try
                            {
                                try
                                {
                                    // A public placeholder creation may still need this live library
                                    // for its first binding and protected membership registration.
                                    try
                                    {
                                        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) &&
                                            provider is MirrorPulseDemandProvider { NamespacePublisher: { } publication })
                                            await publication.CloseAndDrainAsync().ConfigureAwait(false);
                                    }
                                    finally { await fileSystem.DisposeAsync().ConfigureAwait(false); }
                                }
                                finally { if (workDrained is not null) await workDrained.ConfigureAwait(false); }
                            }
                            finally
                            {
                                try { if (_permissions is not null) await _permissions.DisposeAsync().ConfigureAwait(false); }
                                finally
                                {
                                    try
                                    {
                                        if (_initializationProtection is not null && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
                                            await _initializationProtection.DisposeAsync().ConfigureAwait(false);
                                    }
                                    finally
                                    {
                                        try
                                        {
                                            if (_scopedAnchorProtection is not null && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
                                                await _scopedAnchorProtection.DisposeAsync().ConfigureAwait(false);
                                        }
                                        finally
                                        {
                                            if (_startupProtection is not null && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
                                                await _startupProtection.DisposeAsync().ConfigureAwait(false);
                                        }
                                    }
                                }
                            }
                        }
                    }
                    finally
                    {
                        _initializationGate.Release(); _initializationGate.Dispose();
                        if (_providerDiagnostics is not null) await _providerDiagnostics.DisposeAsync().ConfigureAwait(false);
                    }
                }
                finally
                {
                    _recoveryRequests.Release(); _recoveryRequests.Dispose(); _admissionShutdown.Dispose();
                }
            }
        }
    }
}

/// <summary>
/// Owns one current-user Cloud Files process session. Persistent registration and SQLite state
/// survive ordinary shutdown; only explicit account removal unregisters the root.
/// </summary>
[SupportedOSPlatform("windows10.0.19041")]
public sealed class MirrorPulseCloudHostSession : IAsyncDisposable
{
    private static readonly byte[] RootIdentity = Encoding.UTF8.GetBytes($"{ProductInfo.Edition.IdentityPrefix}/cloud-files/v1");

    private readonly MirrorPulseStoragePaths _paths;
    private readonly MirrorPulseSyncRootRegistrationCoordinator _registration;
    private readonly IMirrorPulseCloudRuntimeFactory _runtimeFactory;
    private readonly MirrorPulseSyncRootOwner _owner;
    private readonly MirrorPulseSyncRootDefinition _definition;
    private readonly MirrorPulseShellRegistrationProfile _profile;
    private IMirrorPulseCloudRuntime? _runtime;
    public ValueTask WaitForReconnectJournalAsync(InstanceId id, CancellationToken token) =>
        (_runtime ?? throw new InvalidOperationException("The Cloud Files session has not started.")).WaitForReconnectJournalAsync(id, token);

    public void NotifyNetworkRestored(InstanceId id) => _runtime?.NotifyNetworkRestored(id);
    public MirrorPulseJournalPumpHealth? JournalHealth => _runtime?.JournalHealth;
    private bool _started;
    private bool _disposed;
    private readonly object _sessionDisposal = new();
    private Task? _sessionDisposeTask;

    public MirrorPulseCloudHostSession(
        MirrorPulseStoragePaths paths,
        MirrorPulseSyncRootRegistrationCoordinator registration,
        IMirrorPulseCloudRuntimeFactory runtimeFactory,
        MirrorPulseSyncRootOwner owner,
        string currentUserSid,
        string displayName)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentNullException.ThrowIfNull(runtimeFactory);
        ArgumentNullException.ThrowIfNull(owner);
        _paths = paths;
        _registration = registration;
        _runtimeFactory = runtimeFactory;
        _owner = owner;
        _definition = new MirrorPulseSyncRootDefinition(paths.SyncRootPath, "0.1.0", ProductInfo.Edition.ProviderId, RootIdentity);
        _profile = MirrorPulseShellSyncRootRegistrar.CreateProfile(_definition, currentUserSid, displayName,
            registration.IconResource);
    }

    public MirrorPulseCloudHostSession(
        MirrorPulseStoragePaths paths,
        MirrorPulseSyncRootRegistrationCoordinator registration,
        IMirrorPulseCloudRuntimeFactory runtimeFactory,
        MirrorPulseSyncRootOwner owner,
        string currentUserSid,
        IEnumerable<AdapterInstance> instances,
        IEnumerable<RootRegistration> registrations)
        : this(paths, registration, runtimeFactory, owner, currentUserSid,
            MirrorPulseSyncRootDisplayName.Resolve(instances, registrations))
    {
    }

    public MirrorPulseSyncRootDefinition Definition => _definition;

    public string? RemovalState { get; private set; }
    public bool IsRegistrationSuspended => RemovalState is not null;

    public MirrorPulseShellRegistrationProfile ShellProfile => _profile;
    public IReadOnlyList<MirrorPulseNamespaceStartupRoot> NamespaceStartupResults => _runtime?.NamespaceStartupResults ?? [];

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask RemoveDeploymentAsync(InstanceId id, Func<CancellationToken, Task> commit, CancellationToken token)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files session has not started.");
        return _runtime.RemoveDeploymentAsync(id, commit, token);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask RefreshDeploymentRootAsync(RootRegistration root, CancellationToken token)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files session has not started.");
        return _runtime.RefreshDeploymentRootAsync(root, token);
    }

    public static MirrorPulseCloudHostSession CreateDefault(MirrorPulseStoragePaths paths, string displayName)
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? throw new InvalidOperationException("The current Windows user has no SID.");
        return new(
            paths,
            MirrorPulseSyncRootRegistrationCoordinator.CreateDefault(),
            new CfSharpMirrorPulseCloudRuntimeFactory(),
            MirrorPulseSyncRootOwner.CreateDefault(),
            sid,
            displayName);
    }

    public static MirrorPulseCloudHostSession CreateDefault(
        MirrorPulseStoragePaths paths,
        IEnumerable<AdapterInstance> instances,
        IEnumerable<RootRegistration> registrations) =>
        CreateDefault(paths, MirrorPulseSyncRootDisplayName.Resolve(instances, registrations));

    public static MirrorPulseCloudHostSession CreateDefault(
        MirrorPulseStoragePaths paths,
        IEnumerable<AdapterInstance> instances,
        IEnumerable<RootRegistration> registrations,
        ICloudDemandProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? throw new InvalidOperationException("The current Windows user has no SID.");
        return new(paths, MirrorPulseSyncRootRegistrationCoordinator.CreateDefault(),
            new CfSharpMirrorPulseCloudRuntimeFactory(provider),
            MirrorPulseSyncRootOwner.CreateDefault(), sid, instances, registrations);
    }

    public static MirrorPulseCloudHostSession CreateDefault(
        MirrorPulseStoragePaths paths,
        IEnumerable<AdapterInstance> instances,
        IEnumerable<RootRegistration> registrations,
        ICloudDemandProvider provider,
        IMirrorPulseWorkerUploadTransport uploads,
        IMirrorPulseWorkerStatTransport stats,
        MirrorPulseRootRouter router,
        MirrorPulseProductCatalog catalog,
        Func<InstanceId, bool> mayDispatch,
        MirrorPulseConflictCenter? conflicts = null,
        MirrorPulseConflictNotificationBridge? notifications = null,
        IMirrorPulseWorkerMutationTransport? mutations = null,
        MirrorPulseInstanceScheduler? scheduler = null,
        MirrorPulseNamespaceExecutionSession? namespaceExecution = null,
        MirrorPulseNamespaceActor? namespaceActor = null,
        MirrorPulseNamespaceWorkAdmission? namespaceWork = null,
        bool initializeNamespaceOnStart = false,
        MirrorPulseTransferWorkerServices? transfers = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(uploads);
        ArgumentNullException.ThrowIfNull(stats);
        ArgumentNullException.ThrowIfNull(router);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(mayDispatch);
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? throw new InvalidOperationException("The current Windows user has no SID.");
        return new(paths, MirrorPulseSyncRootRegistrationCoordinator.CreateDefault(),
            new CfSharpMirrorPulseCloudRuntimeFactory(provider, uploads, stats, mutations, router, catalog,
                mayDispatch, conflicts, notifications, scheduler, namespaceExecution, namespaceActor, namespaceWork, initializeNamespaceOnStart, transfers),
            MirrorPulseSyncRootOwner.CreateDefault(), sid, instances, registrations);
    }

    public async ValueTask StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
        {
            throw new InvalidOperationException("The Cloud Files Host session has already started.");
        }

        if (!_owner.TryAcquire(TimeSpan.Zero))
        {
            throw new InvalidOperationException("Another MirrorPulse Host owns this user's Cloud Files root.");
        }

        try
        {
            _owner.EnsureHeld();
            var checkpoint = new MirrorPulseRemovalJournal(_paths, _profile).Read();
            if (checkpoint is { Phase: not RemovalPhase.Connected })
            {
                // Even a crash before the first native effect requires explicit recovery.
                // Keep the lease and allow only the management plane to start.
                RemovalState = checkpoint.Phase.ToString();
                return;
            }
            await _registration.EnsureRegisteredAsync(_definition, _profile, cancellationToken).ConfigureAwait(false);
            _runtime = _runtimeFactory.Create(_paths);
            await _runtime.StartAsync(cancellationToken).ConfigureAwait(false);
            _started = true;
        }
        catch (Exception startFailure)
        {
            try
            {
                await DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException(
                    "Cloud Files startup and resource cleanup both failed.",
                    startFailure,
                    cleanupFailure);
            }

            throw;
        }
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceMemberRegistration> CreateNamespaceMemberAsync(Guid operationId, Guid parentMemberId,
        string name, bool isDirectory, CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null)
            throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.CreateNamespaceMemberAsync(operationId, parentMemberId, name, isDirectory, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceTransferCopy> PrepareNamespaceTransferAsync(Guid operationId, Guid memberId,
        Guid targetParentMemberId, string name, CancellationToken token = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.PrepareNamespaceTransferAsync(operationId, memberId, targetParentMemberId, name, token);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<bool> PrepareDirectoryNamespaceTransferAsync(Guid operationId, Guid memberId,
        Guid targetParentMemberId, string name, CancellationToken token)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.PrepareDirectoryNamespaceTransferAsync(operationId, memberId, targetParentMemberId, name, token);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<bool> ResumeDirectoryNamespaceTransferAsync(Guid operationId, CancellationToken token)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.ResumeDirectoryNamespaceTransferAsync(operationId, token);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceTransferCopy> CopyNamespaceTransferAsync(Guid operationId, CancellationToken token = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.CopyNamespaceTransferAsync(operationId, token);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceTransferCopy> VerifyNamespaceTransferTargetAsync(Guid operationId, CancellationToken token = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.VerifyNamespaceTransferTargetAsync(operationId, token);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceTransferCopy> PrepareNamespaceTransferTargetBirthAsync(Guid operationId, CancellationToken token = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.PrepareNamespaceTransferTargetBirthAsync(operationId, token);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceTransferCopy> PublishNamespaceTransferTargetAsync(Guid operationId, CancellationToken token = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.PublishNamespaceTransferTargetAsync(operationId, token);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceTransferCopy> DeleteNamespaceTransferSourceAsync(Guid operationId, CancellationToken token = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.DeleteNamespaceTransferSourceAsync(operationId, token);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceRetirement> RetireNamespaceTransferSourceAsync(Guid operationId, CancellationToken token = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.RetireNamespaceTransferSourceAsync(operationId, token);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceTransferCopy> CompleteNamespaceTransferAsync(Guid operationId, CancellationToken token = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.CompleteNamespaceTransferAsync(operationId, token);
    }

    public ValueTask<MirrorPulseNamespaceTransferCopy> ReadNamespaceTransferAsync(Guid operationId, CancellationToken token = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.ReadNamespaceTransferAsync(operationId, token);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceBirthPlan> PrepareNamespaceImportAsync(Guid operationId, Guid parentMemberId,
        string name, string sourcePath, CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.PrepareNamespaceImportAsync(operationId, parentMemberId, name, sourcePath, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceMemberRegistration> ExecuteNamespaceImportAsync(Guid operationId,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.ExecuteNamespaceImportAsync(operationId, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceImportStatus> ReadNamespaceImportStatusAsync(Guid operationId,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.ReadNamespaceImportStatusAsync(operationId, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask ChangeFileAvailabilityAsync(string relativePath, bool pin, Action beginCommit, CancellationToken cancellationToken)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.ChangeFileAvailabilityAsync(relativePath, pin, beginCommit, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public async Task<DetachedTreeReview> ReviewDetachedAsync(CancellationToken token)
    {
        _owner.EnsureHeld();
        var journal = new MirrorPulseRemovalJournal(_paths, _profile);
        if (_started || _runtime is not null || RemovalState != nameof(RemovalPhase.Disconnected) ||
            journal.Read() is not { Phase: RemovalPhase.Disconnected } checkpoint)
            throw new InvalidOperationException("Review requires a disconnected edition.");
        MirrorPulseShellSyncRootRegistrar.RequireAbsent(_profile);
        await _registration.RequireCloudRegistrationAbsentAsync(_definition, token).ConfigureAwait(false);
        var plan = journal.ReadPlan(checkpoint);
        var actual = await MirrorPulseWindowsNamespacePermissionLease.InspectDetachedTreeAsync(_paths.SyncRootPath, token).ConfigureAwait(false);
        _owner.EnsureHeld();
        MirrorPulseShellSyncRootRegistrar.RequireAbsent(_profile);
        if (journal.Read() != checkpoint) throw new InvalidOperationException("The registration changed during review.");
        return plan.CompareDetached(actual);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseRemovalInventory> PreviewRemovalAsync(CancellationToken token)
    {
        _owner.EnsureHeld();
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.PreviewRemovalAsync(token);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceMemberInspection> InspectNamespaceMemberAsync(string relativePath,
        bool isDirectory, CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null)
            throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.InspectNamespaceMemberAsync(relativePath, isDirectory, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceReplacementExecution> PrepareNamespaceReplacementAsync(Guid operationId, Guid memberId,
        string sourcePath, CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.PrepareNamespaceReplacementAsync(operationId, memberId, sourcePath, cancellationToken);
    }

    public ValueTask<IReadOnlyList<MirrorPulseNamespacePermissionTree>> ReadNamespacePermissionTreesAsync(RootId rootId,
        Guid? afterManifestId = null, int limit = 256, CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.ReadNamespacePermissionTreesAsync(rootId, afterManifestId, limit, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceInitializationCompletion> InitializeNamespaceProtectionAsync(Guid operationId,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.InitializeNamespaceProtectionAsync(operationId, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceInitializationCompletion> RecoverNamespaceCurrentTreeAsync(Guid operationId,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null)
            throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.RecoverNamespaceCurrentTreeAsync(operationId, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceInitializationCompletion> RecoverNamespaceRootAsync(Guid operationId, RootId rootId,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.RecoverNamespaceRootAsync(operationId, rootId, cancellationToken);
    }

    public ValueTask<MirrorPulseNamespaceInitializationStatus> ReadNamespaceInitializationStatusAsync(Guid operationId,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.ReadNamespaceInitializationStatusAsync(operationId, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespacePermissionTreeResult> RecoverNamespaceOriginalTreeAsync(Guid manifestId,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.RecoverNamespaceOriginalTreeAsync(manifestId, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceReplacementCompletion> ExecuteNamespaceReplacementAsync(Guid operationId,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.ExecuteNamespaceReplacementAsync(operationId, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceReplacementStatus> ReadNamespaceReplacementStatusAsync(Guid operationId,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.ReadNamespaceReplacementStatusAsync(operationId, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<IReadOnlyList<MirrorPulseNamespaceMemberTreeEntry>> ReadNamespaceMemberTreeAsync(Guid memberId,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null)
            throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.ReadNamespaceMemberTreeAsync(memberId, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceMemberMoveIntent> PrepareNamespaceMemberMoveAsync(Guid operationId, Guid memberId,
        Guid targetParentMemberId, string targetName, CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null)
            throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.PrepareNamespaceMemberMoveAsync(operationId, memberId, targetParentMemberId, targetName, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceMemberMoveCompletion> ExecuteNamespaceMemberMoveAsync(
        Guid operationId, CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null)
            throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.ExecuteNamespaceMemberMoveAsync(operationId, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceMemberMoveStatus> ReadNamespaceMemberMoveStatusAsync(Guid operationId,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null)
            throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.ReadNamespaceMemberMoveStatusAsync(operationId, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceRetirement> PrepareNamespaceMemberRetirementAsync(Guid operationId, Guid memberId,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.PrepareNamespaceMemberRetirementAsync(operationId, memberId, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceRetirement> ExecuteNamespaceMemberRetirementAsync(Guid operationId,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.ExecuteNamespaceMemberRetirementAsync(operationId, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceRetirement> ReadNamespaceMemberRetirementAsync(Guid operationId,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.ReadNamespaceMemberRetirementAsync(operationId, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceRetirementBatch> PrepareNamespaceRetirementBatchAsync(Guid operationId, Guid memberId,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.PrepareNamespaceRetirementBatchAsync(operationId, memberId, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceRetirementBatch> ExecuteNamespaceRetirementBatchAsync(Guid operationId,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.ExecuteNamespaceRetirementBatchAsync(operationId, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceRetirementBatch> ReadNamespaceRetirementBatchAsync(Guid operationId,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.ReadNamespaceRetirementBatchAsync(operationId, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseNamespaceBirthRecoveryResult> ExecuteNamespaceBirthRecoveryAsync(
        Guid recoveryId, CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null)
            throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.ExecuteNamespaceBirthRecoveryAsync(recoveryId, cancellationToken);
    }

    public ValueTask<MirrorPulseCloudStatusSnapshot> ReadStatusAsync(
        IEnumerable<InstanceId> instanceIds,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null)
        {
            throw new InvalidOperationException("The Cloud Files Host session has not started.");
        }

        return _runtime.ReadStatusAsync(instanceIds, cancellationToken);
    }

    public ValueTask<ReadOnlyMemory<byte>?> ReadRemotePollCursorAsync(RootRegistration root, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.ReadRemotePollCursorAsync(root, cancellationToken);
    }

    public ValueTask<MirrorPulsePollRevision> CompareFileRevisionAsync(RootRegistration root, CloudPlaceholderIdentity identity, string path, long length, CancellationToken token)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.CompareFileRevisionAsync(root, identity, path, length, token);
    }

    public ValueTask<IReadOnlySet<Guid>> ReadMaterializedRemoteItemsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.ReadMaterializedRemoteItemsAsync(itemIds, cancellationToken);
    }

    public ValueTask<MirrorPulseManagedRootRenameRecovery> RecoverManagedRootRenameAsync(
        Guid operationId, CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null)
            throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.RecoverManagedRootRenameAsync(operationId, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseRootRenameHistory> PrepareManagedRootRenameAsync(RootId rootId, string label,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.PrepareManagedRootRenameAsync(rootId, label, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseManagedRootRenameExecution> ExecuteManagedRootRenameAsync(Guid operationId,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.ExecuteManagedRootRenameAsync(operationId, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseManagedRootRenameCancellation> CancelManagedRootRenameAsync(Guid operationId,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.CancelManagedRootRenameAsync(operationId, cancellationToken);
    }

    public ValueTask<MirrorPulseRemoteBatchResult> ApplyRemoteBatchAsync(
        InstanceId instanceId,
        CloudRemoteChangeBatch batch,
        MirrorPulseProductCatalog catalog,
        MirrorPulseConflictCenter center,
        MirrorPulseConflictNotificationBridge notifications,
        CloudRemoteApplyOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null)
        {
            throw new InvalidOperationException("The Cloud Files Host session has not started.");
        }

        return _runtime.ApplyRemoteBatchAsync(instanceId, batch, catalog, center, notifications,
            options, cancellationToken);
    }

    public ValueTask<MirrorPulseRemoteBatchResult> ApplyAdapterRemoteBatchAsync(InstanceId instanceId, AdapterRemoteChangeBatch batch,
        MirrorPulseProductCatalog catalog, MirrorPulseConflictCenter center, MirrorPulseConflictNotificationBridge notifications,
        CloudRemoteApplyOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.ApplyAdapterRemoteBatchAsync(instanceId, batch, catalog, center, notifications, options, cancellationToken);
    }

    public ValueTask<MirrorPulseRemoteBatchResult> ApplyAdmittedRemoteBatchAsync(InstanceId instanceId, CloudRemoteChangeBatch batch,
        MirrorPulseProductCatalog catalog, MirrorPulseConflictCenter center, MirrorPulseConflictNotificationBridge notifications,
        MirrorPulseNamespaceWorkAdmission.WorkLease admission, CloudRemoteApplyOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.ApplyAdmittedRemoteBatchAsync(instanceId, batch, catalog, center, notifications, admission, options, cancellationToken);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public ValueTask<MirrorPulseCoalescedConflictRemoteObservation?> RefreshConflictVersionAsync(Guid commandId, Guid conflictId,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.RefreshConflictVersionAsync(commandId, conflictId, cancellationToken);
    }

    public ValueTask<MirrorPulseConflictResolution> ApplyUploadConflictAsync(
        Guid conflictId,
        MirrorPulseConflictAction action,
        ConflictRequestIntent? intent, CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null)
        {
            throw new InvalidOperationException("The Cloud Files Host session has not started.");
        }

        return _runtime.ApplyUploadConflictAsync(conflictId, action, intent, cancellationToken);
    }

    public ValueTask<UploadConflictEvidence> ReadUploadEvidenceAsync(MirrorPulseConflictRecord conflict,
        MirrorPulseJournalCoalescingPlan? group, CancellationToken token) =>
        _started && _runtime is not null ? _runtime.ReadUploadEvidenceAsync(conflict, group, token) :
            ValueTask.FromResult(default(UploadConflictEvidence));

    public ValueTask<(bool CanDismiss, bool CanApplyDelete, bool CanCopyRemote)> ReadRemoteChoicesAsync(
        MirrorPulseConflictRecord conflict, CancellationToken token) =>
        _started && _runtime is not null ? _runtime.ReadRemoteChoicesAsync(conflict, token) : ValueTask.FromResult((false, false, false));

    public ValueTask<MirrorPulseRemoteConflictActionOutcome> ApplyRemoteConflictAsync(
        Guid conflictId,
        MirrorPulseConflictAction action,
        MirrorPulseProductCatalog catalog,
        ConflictRequestIntent? intent, CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null)
        {
            throw new InvalidOperationException("The Cloud Files Host session has not started.");
        }

        return _runtime.ApplyRemoteConflictAsync(conflictId, action, catalog, intent, cancellationToken);
    }

    public ValueTask<MirrorPulseRemoteDeleteResolution> RecoverRemoteDeleteResolutionAsync(Guid commandId,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.RecoverRemoteDeleteResolutionAsync(commandId, cancellationToken);
    }

    public ValueTask<MirrorPulseNamespaceRemoteUpdate> RecoverRemoteUpdateAsync(Guid operationId,
        CancellationToken cancellationToken = default)
    {
        if (!_started || _runtime is null) throw new InvalidOperationException("The Cloud Files Host session has not started.");
        return _runtime.RecoverRemoteUpdateAsync(operationId, cancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        lock (_sessionDisposal) return new(_sessionDisposeTask ??= DisposeSessionCoreAsync());
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public async Task RestoreVerifiedRootAsync(Action<RegistrationStage> phase, CancellationToken token)
    {
        _owner.EnsureHeld();
        if (_started || _runtime is not null || !IsRegistrationSuspended)
            throw new InvalidOperationException("Explicit remount requires a suspended Host.");
        var journal = new MirrorPulseRemovalJournal(_paths, _profile);
        var checkpoint = journal.Read() ?? throw new InvalidDataException("Missing removal checkpoint.");
        if (checkpoint.Phase == RemovalPhase.Disconnecting)
        {
            phase(RegistrationStage.CheckRoot);
            if (MirrorPulseShellSyncRootRegistrar.TryGetRegisteredPath(_profile.RegistrationId, out _))
            {
                checkpoint = journal.ResumeRegistered(checkpoint, token);
                RemovalState = checkpoint.Phase.ToString();
            }
            else
            {
                await VerifyDisconnectedAsync(journal, checkpoint, token).ConfigureAwait(false);
                checkpoint = journal.Read()!;
            }
        }
        if (checkpoint.Phase is not (RemovalPhase.Disconnected or RemovalPhase.Reconnecting))
            throw new InvalidOperationException("This edition is not disconnected.");
        var plan = journal.ReadPlan(checkpoint);
        _runtime = _runtimeFactory.Create(_paths);
        if (_runtime is not IRemovalRecovery recovery) throw new NotSupportedException("Remount requires the original provider.");
        await recovery.RestoreAsync(checkpoint, plan, async () =>
        {
            _owner.EnsureHeld();
            if (checkpoint.Phase == RemovalPhase.Disconnected)
            {
                MirrorPulseShellSyncRootRegistrar.RequireAbsent(_profile);
                await _registration.RequireCloudRegistrationAbsentAsync(_definition, token).ConfigureAwait(false);
                checkpoint = await journal.AdvanceAsync(checkpoint, RemovalPhase.Reconnecting, token).ConfigureAwait(false);
                RemovalState = checkpoint.Phase.ToString();
            }
            else if (MirrorPulseShellSyncRootRegistrar.TryGetRegisteredPath(_profile.RegistrationId, out _))
            {
                MirrorPulseShellSyncRootRegistrar.RequireMatchingRegistration(_profile);
                return;
            }
            else
            {
                // A reconnect interrupted before registration still has an ordinary tree.
                MirrorPulseShellSyncRootRegistrar.RequireAbsent(_profile);
                await _registration.RequireCloudRegistrationAbsentAsync(_definition, token).ConfigureAwait(false);
                await journal.RequireDetachedAsync(checkpoint, token).ConfigureAwait(false);
            }
            await _registration.EnsureRegisteredAsync(_definition, _profile, token).ConfigureAwait(false);
            MirrorPulseShellSyncRootRegistrar.RequireMatchingRegistration(_profile);
        }, phase, token).ConfigureAwait(false);
        phase(RegistrationStage.StopRuntime);
        await _runtime.DisposeAsync().ConfigureAwait(false);
        _runtime = null;
        _owner.EnsureHeld();
        MirrorPulseShellSyncRootRegistrar.RequireMatchingRegistration(_profile);
        await journal.AdvanceAsync(checkpoint, RemovalPhase.Connected, token).ConfigureAwait(false);
        // Keep this management-only process suspended until it exits.
    }

    // The Host serializes deployment and settings changes, and stops this session
    // after any attempt that enters exclusive recovery (including failed drains).
    [SupportedOSPlatform("windows10.0.26100")]
    public async Task DisconnectVerifiedRootAsync(Guid operationId, string digest, bool releaseOnline, Action<RegistrationStage> phase, CancellationToken token)
    {
        _owner.EnsureHeld();
        if (!_started || _runtime is not IRemovalPreparation preparation || operationId == Guid.Empty)
            throw new InvalidOperationException("An active Host and a removal operation are required.");
        MirrorPulseShellSyncRootRegistrar.RequireMatchingRegistration(_profile);
        var journal = new MirrorPulseRemovalJournal(_paths, _profile);
        RemovalCheckpoint? checkpoint = null;
        await preparation.PrepareRemovalAsync(digest, releaseOnline, expected =>
        {
            _owner.EnsureHeld();
            MirrorPulseShellSyncRootRegistrar.RequireMatchingRegistration(_profile);
            token.ThrowIfCancellationRequested();
            checkpoint = journal.Begin(operationId, digest, expected);
            RemovalState = checkpoint.Phase.ToString();
        }, phase, token).ConfigureAwait(false);
        if (checkpoint is null) throw new InvalidOperationException("Removal preparation did not commit.");
        // The checkpoint now owns recovery even if the caller leaves or disposal fails.
        _started = false;
        phase(RegistrationStage.StopRuntime);
        await _runtime.DisposeAsync().ConfigureAwait(false);
        _runtime = null;
        _owner.EnsureHeld();
        MirrorPulseShellSyncRootRegistrar.RequireMatchingRegistration(_profile);
        phase(RegistrationStage.Unregister);
        _registration.UnregisterForRemoval(_definition, _profile);
        phase(RegistrationStage.VerifyOrdinaryFiles);
        await VerifyDisconnectedAsync(journal, checkpoint, CancellationToken.None).ConfigureAwait(false);
    }

    [SupportedOSPlatform("windows10.0.26100")]
    private async Task VerifyDisconnectedAsync(MirrorPulseRemovalJournal journal, RemovalCheckpoint checkpoint, CancellationToken token)
    {
        _owner.EnsureHeld();
        await _registration.RequireCloudRegistrationAbsentAsync(_definition, token).ConfigureAwait(false);
        MirrorPulseShellSyncRootRegistrar.RequireAbsent(_profile);
        var verified = await journal.AdvanceAsync(checkpoint, RemovalPhase.Disconnected, token).ConfigureAwait(false);
        RemovalState = verified.Phase.ToString();
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public void RequireEmptyOwnedRoot()
    {
        _owner.EnsureHeld();
        MirrorPulseShellSyncRootRegistrar.RequireMatchingRegistration(_profile);
        if (Directory.EnumerateFileSystemEntries(_profile.SyncRootPath).Any())
            throw new InvalidOperationException("Only an empty sync folder can be disconnected.");
    }

    [SupportedOSPlatform("windows10.0.26100")]
    public async ValueTask DisconnectEmptyRootAsync()
    {
        RequireEmptyOwnedRoot();
        _started = false;
        if (_runtime is not null) await _runtime.DisposeAsync().ConfigureAwait(false);
        _runtime = null;
        // Recheck after callback drainage, while both edition ownership leases are held.
        RequireEmptyOwnedRoot();
        _registration.UnregisterForRemoval(_definition, _profile);
        await _registration.RequireCloudRegistrationAbsentAsync(_definition, CancellationToken.None).ConfigureAwait(false);
        MirrorPulseShellSyncRootRegistrar.RequireAbsent(_profile);
    }

    private async Task DisposeSessionCoreAsync()
    {
        _disposed = true;
        _started = false;
        var runtime = _runtime;
        _runtime = null;
        await MirrorPulseHostResourceCleanup.RunAsync([
            () => runtime?.DisposeAsync() ?? ValueTask.CompletedTask,
            () => { _owner.Dispose(); return ValueTask.CompletedTask; }
        ]).ConfigureAwait(false);
    }
}
