namespace MirrorPulse.Control.Contracts;

/// <summary>
/// Stable names and metadata for commands exposed by Host to all clients.
/// </summary>
public static class MirrorPulseControlCommands
{
    public const string HostStatus = "host.status";
    public const string HostStart = "host.start";
    public const string HostStop = "host.stop";
    public const string HostRestart = "host.restart";

    public const string AdapterList = "adapter.list";
    public const string AdapterInstall = "adapter.install";
    public const string AdapterReview = "adapter.review";
    public const string AdapterPublisherList = "adapter.publisher.list";
    public const string AdapterPublisherTrust = "adapter.publisher.trust";
    public const string AdapterPublisherRevoke = "adapter.publisher.revoke";
    public const string AdapterRemove = "adapter.remove";

    public const string InstanceList = "instance.list";
    public const string InstanceCreate = "instance.create";
    public const string InstanceConfigure = "instance.configure";
    public const string InstanceAuthorizationStart = "instance.authorization.start";
    public const string InstanceAuthorizationPoll = "instance.authorization.poll";
    public const string InstanceAuthorizationCancel = "instance.authorization.cancel";
    public const string InstanceCheckUpdate = "instance.update.check";
    public const string InstanceInstallUpdate = "instance.update.install";
    public const string InstanceRemove = "instance.remove";
    public const string InstanceRetry = "instance.retry";
    public const string InstanceEnable = "instance.enable";
    public const string InstanceSelectVersion = "instance.selectVersion";
    public const string RootList = "root.list";
    public const string RootRecover = "root.recover";
    public const string RootPrepareRename = "root.prepareRename";
    public const string RootExecuteRename = "root.executeRename";
    public const string RootCancelRename = "root.cancelRename";
    public const string NamespaceMemberMove = "namespace.member.move";
    public const string NamespaceMemberMoveStatus = "namespace.member.moveStatus";
    public const string NamespaceMemberRetirement = "namespace.member.retire";
    public const string NamespaceMemberRetirementStatus = "namespace.member.retirementStatus";
    public const string NamespaceRemoteRetirementStatus = "namespace.remote.retirementStatus";
    public const string NamespaceRemoteRetirements = "namespace.remote.retirements";
    public const string NamespaceRemoteDeleteStatus = "namespace.remote.deleteStatus";
    public const string NamespaceRemoteDeletes = "namespace.remote.deletes";
    public const string NamespaceRemoteDeleteRecover = "namespace.remote.recoverDelete";
    public const string NamespaceRemoteUpdateStatus = "namespace.remote.updateStatus";
    public const string NamespaceRemoteUpdates = "namespace.remote.updates";
    public const string NamespaceRemoteUpdateRecover = "namespace.remote.recoverUpdate";
    public const string NamespaceTransferStatus = "namespace.transfer.status";
    public const string NamespaceTransfers = "namespace.transfer.list";
    public const string NamespaceTransferPrepare = "namespace.transfer.prepare";
    public const string NamespaceTransferMove = "namespace.transfer.move";
    public const string NamespaceTransferResume = "namespace.transfer.resume";
    public const string NamespaceMemberPrepareRetirement = "namespace.member.prepareRetire";
    public const string NamespaceMemberCreate = "namespace.member.create";
    public const string NamespaceMemberPrepareImport = "namespace.member.prepareImport";
    public const string NamespaceMemberImport = "namespace.member.import";
    public const string NamespaceMemberImportStatus = "namespace.member.importStatus";
    public const string NamespaceMemberPrepareReplace = "namespace.member.prepareReplace";
    public const string NamespaceMemberReplace = "namespace.member.replace";
    public const string NamespaceMemberReplacementStatus = "namespace.member.replacementStatus";
    public const string NamespaceProtectionCaptures = "namespace.protection.captures";
    public const string NamespaceProtectionRecoverTree = "namespace.protection.recoverTree";
    public const string NamespaceProtectionInitialize = "namespace.protection.initialize";
    public const string NamespaceProtectionRecoverCurrent = "namespace.protection.recoverCurrent";
    public const string NamespaceProtectionRecoverRoot = "namespace.protection.recoverRoot";
    public const string NamespaceProtectionInitializationStatus = "namespace.protection.initializationStatus";
    public const string NamespaceProtectionInitializations = "namespace.protection.initializations";
    public const string NamespaceMemberInspect = "namespace.member.inspect";
    public const string NamespaceMemberTree = "namespace.member.tree";
    public const string NamespaceMemberPrepareMove = "namespace.member.prepareMove";
    public const string NamespaceBirthRecover = "namespace.birth.recover";

    public const string SyncBlocked = "sync.blocked";
    public const string SyncStatus = "sync.status";
    public const string PinFile = "sync.pin";
    public const string FreeSpace = "sync.free-space";
    public const string SyncRefresh = "sync.refresh";
    public const string ConflictList = "conflict.list";
    public const string ConflictSnooze = "conflict.snooze";
    public const string ConflictResolve = "conflict.resolve";
    public const string ConflictRefreshVersion = "conflict.refreshVersion";

    public const string OperationStart = "operation.start";
    public const string OperationGet = "operation.get";
    public const string OperationWatch = "operation.watch";
    public const string OperationCancel = "operation.cancel";

    public const string SettingsGet = "settings.get";
    public const string SettingsSet = "settings.set";
    public const string DiagnosticsPreview = "diagnostics.preview";
    public const string DiagnosticsCollect = "diagnostics.collect";

    public static IReadOnlyList<MirrorPulseControlCommandDescriptor> Catalog { get; } =
    [
        new(HostStatus, "host", false, false),
        new(HostStart, "host", true, false),
        new(HostStop, "host", true, false),
        new(HostRestart, "host", true, false),
        new(AdapterList, "adapter", false, false),
        new(AdapterInstall, "adapter", true, false),
        new(AdapterReview, "adapter", false, true),
        new(AdapterPublisherList, "adapter", false, false),
        new(AdapterPublisherTrust, "adapter", true, true),
        new(AdapterPublisherRevoke, "adapter", true, false),
        new(AdapterRemove, "adapter", true, false),
        new(InstanceList, "instance", false, false),
        new(InstanceCreate, "instance", true, true),
        new(InstanceConfigure, "instance", true, true),
        new(InstanceAuthorizationStart, "instance", true, false),
        new(InstanceAuthorizationPoll, "instance", true, false),
        new(InstanceAuthorizationCancel, "instance", true, false),
        new(InstanceCheckUpdate, "instance", false, false),
        new(InstanceInstallUpdate, "instance", true, false),
        new(InstanceRemove, "instance", true, false),
        new(InstanceRetry, "instance", true, false),
        new(InstanceEnable, "instance", true, false),
        new(InstanceSelectVersion, "instance", true, false),
        new(RootList, "root", false, false),
        new(RootRecover, "root", true, false),
        new(RootPrepareRename, "root", true, false),
        new(RootExecuteRename, "root", true, false),
        new(RootCancelRename, "root", true, false),
        new(NamespaceMemberMove, "namespace", true, false),
        new(NamespaceMemberMoveStatus, "namespace", false, false),
        new(NamespaceMemberRetirement, "namespace", true, false),
        new(NamespaceMemberRetirementStatus, "namespace", false, false),
        new(NamespaceRemoteRetirementStatus, "namespace", false, false),
        new(NamespaceRemoteRetirements, "namespace", false, false),
        new(NamespaceRemoteDeleteStatus, "namespace", false, false),
        new(NamespaceRemoteDeletes, "namespace", false, false),
        new(NamespaceRemoteDeleteRecover, "namespace", true, false),
        new(NamespaceRemoteUpdateStatus, "namespace", false, false),
        new(NamespaceRemoteUpdates, "namespace", false, false),
        new(NamespaceRemoteUpdateRecover, "namespace", true, false),
        new(NamespaceTransferStatus, "namespace", false, false),
        new(NamespaceTransfers, "namespace", false, false),
        new(NamespaceTransferPrepare, "namespace", true, false),
        new(NamespaceTransferMove, "namespace", true, false),
        new(NamespaceTransferResume, "namespace", true, false),
        new(NamespaceMemberPrepareRetirement, "namespace", true, false),
        new(NamespaceMemberCreate, "namespace", true, false),
        new(NamespaceMemberPrepareImport, "namespace", true, false),
        new(NamespaceMemberImport, "namespace", true, false),
        new(NamespaceMemberImportStatus, "namespace", false, false),
        new(NamespaceMemberPrepareReplace, "namespace", true, false),
        new(NamespaceMemberReplace, "namespace", true, false),
        new(NamespaceMemberReplacementStatus, "namespace", false, false),
        new(NamespaceProtectionCaptures, "namespace", false, false),
        new(NamespaceProtectionRecoverTree, "namespace", true, false),
        new(NamespaceProtectionInitialize, "namespace", true, false),
        new(NamespaceProtectionRecoverCurrent, "namespace", true, false),
        new(NamespaceProtectionRecoverRoot, "namespace", true, false),
        new(NamespaceProtectionInitializationStatus, "namespace", false, false),
        new(NamespaceProtectionInitializations, "namespace", false, false),
        new(NamespaceMemberInspect, "namespace", false, false),
        new(NamespaceMemberTree, "namespace", false, false),
        new(NamespaceMemberPrepareMove, "namespace", true, false),
        new(NamespaceBirthRecover, "namespace", true, false),
        new(SyncBlocked, "sync", false, false),
        new(SyncStatus, "sync", false, false),
        new(SyncRefresh, "sync", true, false),
        new(ConflictList, "conflict", false, false),
        new(ConflictSnooze, "conflict", true, false),
        new(ConflictResolve, "conflict", true, false),
        new(ConflictRefreshVersion, "conflict", true, false),
        new(OperationStart, "operation", true, true),
        new(OperationGet, "operation", false, false),
        new(OperationWatch, "operation", false, false),
        new(OperationCancel, "operation", true, false),
        new(SettingsGet, "settings", false, false),
        new(SettingsSet, "settings", true, true),
        new(DiagnosticsPreview, "diagnostics", false, false),
        new(DiagnosticsCollect, "diagnostics", false, false)
    ];
}

/// <summary>
/// Describes a command without coupling clients to its implementation.
/// </summary>
public sealed record MirrorPulseControlCommandDescriptor(
    string Name,
    string Category,
    bool Mutating,
    bool AcceptsSensitiveInput);
