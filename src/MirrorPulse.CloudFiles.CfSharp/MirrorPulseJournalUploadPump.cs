using System.Runtime.Versioning;
using System.Security.Cryptography;
using CfSharp;
using MirrorPulse.Core.CloudFiles;
using MirrorPulse.Core.Conflicts;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Diagnostics;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp;

/// <summary>
/// Continuously delivers supported file operations from CfSharp's durable local journal to the
/// selected Worker. The CfSharp acknowledgement is written only after the Worker confirms its
/// conditional upload, so a crash leaves the same operation available after restart.
/// </summary>
[SupportedOSPlatform("windows10.0.16299")]
public sealed partial class MirrorPulseJournalUploadPump : IAsyncDisposable
{
    private readonly MirrorPulseNamespaceCreationCoordinator? _discovery;
    private readonly CloudLocalChangeFeed _feed;
    private readonly MirrorPulseRootRouter _router;
    private readonly MirrorPulseJournalUploadSource _source;
    private readonly MirrorPulseJournalUploadCompletion _completion;
    private readonly MirrorPulseCfSharpStateSession _state;
    private readonly MirrorPulseProductCatalog _catalog;
    private readonly IMirrorPulseWorkerUploadTransport _uploads;
    private readonly IMirrorPulseWorkerStatTransport _stats;
    private readonly IMirrorPulseWorkerMutationTransport? _mutations;
    private readonly MirrorPulseConflictCenter? _conflicts;
    private readonly MirrorPulseConflictNotificationBridge? _notifications;
    private readonly string _syncRootPath;
    private readonly LocalRollingLogWriter _log;
    private readonly CancellationTokenSource _shutdown = new();
    private Task? _loop;
    private bool _ownsFeed;
    private readonly MirrorPulseJournalPumpRunner _runner = new();
    private readonly MirrorPulseMutationExecutor _mutationExecutor;
    private readonly MirrorPulseMutationReadback _readback;
    private readonly MirrorPulseFullRescanRecovery? _rescan;
    private readonly Func<InstanceId, bool> _mayDispatch;
    private readonly CloudFileSystem? _fileSystem;
    private readonly MirrorPulseInstanceScheduler _scheduler;
    private readonly bool _ownsScheduler;
    private readonly MirrorPulseNamespaceContentConfirmation _contentConfirmation;
    private readonly MirrorPulseNamespaceDirectoryConfirmation _directoryConfirmation;
    private readonly MirrorPulseNamespaceObservationReview? _review;
    private readonly MirrorPulseNamespaceWorkAdmission? _namespaceWork;
    private readonly MirrorPulseJournalCoalescingRecovery _coalescingRecovery;
    private readonly MirrorPulseConflictDeletionRecovery? _deletionRecovery;
    private readonly MirrorPulseConflictDeletionRecovery? _localRemovalRecovery;
    private readonly MirrorPulseConflictKeepBothRecovery? _keepBothRecovery;
    private readonly MirrorPulseConflictRemoteObservationRecovery? _remoteObservationRecovery;
    private readonly MirrorPulseUploadConflictActions? _conflictActions;
    private readonly MirrorPulseRootLabelJournalRecovery? _rootLabelJournalRecovery;
    private readonly MirrorPulseRootLabelJournalAdmission? _rootLabelAdmission;

    private volatile string? _cycleFailure;
    private readonly SemaphoreSlim _wake = new(0, 1);
    public MirrorPulseJournalPumpHealth Health => _loop is { IsCompleted: true } && !_shutdown.IsCancellationRequested
        ? new(false, 1, "JournalPumpStopped") : _cycleFailure is { } code ? new(false, 1, code) : _runner.Health;

    internal void NotifyNetworkRestored(InstanceId instance)
    {
        if (_runner.HasNetworkBacklog(instance) && _mayDispatch(instance) && _wake.CurrentCount == 0)
        {
            try { _wake.Release(); }
            catch (SemaphoreFullException) { /* An earlier edge is still pending. */ }
        }
    }

    public MirrorPulseJournalUploadPump(
        CloudLocalChangeFeed feed,
        MirrorPulseRootRouter router,
        MirrorPulseProductCatalog catalog,
        IMirrorPulseWorkerUploadTransport uploads,
        IMirrorPulseWorkerStatTransport stats,
        MirrorPulseCfSharpStateSession state,
        string syncRootPath,
        string dataRootPath,
        Func<InstanceId, bool> mayDispatch,
        MirrorPulseJournalUploadCompletion completion,
        MirrorPulseConflictCenter? conflicts = null,
        MirrorPulseConflictNotificationBridge? notifications = null,
        IMirrorPulseWorkerMutationTransport? mutations = null,
        IMirrorPulseWorkerRangeTransport? ranges = null,
        IMirrorPulseWorkerDirectoryPageSource? directories = null,
        CloudFileSystem? fileSystem = null,
        MirrorPulseInstanceScheduler? scheduler = null,
        MirrorPulseNamespaceActor? namespaceActor = null,
        MirrorPulseNamespaceExecutionSession? namespaceExecution = null,
        MirrorPulseNamespaceWorkAdmission? namespaceWork = null,
        MirrorPulseUploadConflictActions? conflictActions = null,
        IMirrorPulseRetiredTransferObservationHandler? retiredSources = null,
        MirrorPulseRootLabelJournalRecovery? rootLabelJournal = null,
        MirrorPulseRootLabelJournalAdmission? rootLabelAdmission = null)
    {
        _feed = feed ?? throw new ArgumentNullException(nameof(feed));
        _router = router ?? throw new ArgumentNullException(nameof(router));
        _uploads = uploads ?? throw new ArgumentNullException(nameof(uploads));
        _stats = stats ?? throw new ArgumentNullException(nameof(stats));
        _mutations = mutations;
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _mutationExecutor = new MirrorPulseMutationExecutor(catalog);
        _readback = new MirrorPulseMutationReadback(stats, ranges, directories);
        _fileSystem = fileSystem;
        _ownsScheduler = scheduler is null;
        _scheduler = scheduler ?? new MirrorPulseInstanceScheduler();
        _contentConfirmation = new(catalog, router, namespaceActor, namespaceExecution);
        _directoryConfirmation = new(catalog, router, state, namespaceActor, namespaceExecution);
        _namespaceWork = namespaceWork;
        if (namespaceExecution is not null && namespaceActor is not null && fileSystem is not null)
        {
            _review = new(fileSystem, catalog, router, namespaceExecution, namespaceActor);
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
                _discovery = new(fileSystem, state, catalog, router, namespaceExecution, namespaceActor);
        }
        if (fileSystem is not null)
        {
            var policy = new MirrorPulseFullRescanPolicy(fileSystem, feed, state, router, catalog,
                uploads, stats, mayDispatch, mutations, ranges, directories, conflicts, notifications,
                _scheduler, namespaceActor, namespaceExecution, namespaceWork)
            {
                // The hint is consumed after rescan releases its scheduler and
                // root leases. Recheck current ownership before changing a pin.
                PinnedFileObserved = QueueAvailabilityCheck,
                ResidentFileObserved = (file, snapshot) => HydrationSource?.Hydrations.Writer.TryWrite(
                    new(file.FullPath, snapshot.PlaceholderIdentity.ToArray()))
            };
            _inventory = policy;
            // The upload pump is the single owner of its reconciliation attempts.
            CloudLocalChangeRescan? boundary = null;
            _rescan = new(catalog, token =>
            {
                boundary = feed.BeginFullRescan();
                return policy.ReconcileAsync(token);
            }, token => feed.AcknowledgeFullRescanAsync(boundary!, token), ProjectRescanAsync);
        }
        _conflicts = conflicts;
        _notifications = notifications;
        ArgumentException.ThrowIfNullOrWhiteSpace(syncRootPath);
        ArgumentNullException.ThrowIfNull(mayDispatch);
        _mayDispatch = mayDispatch;
        _syncRootPath = Path.GetFullPath(syncRootPath);
        _log = new LocalRollingLogWriter(Path.Combine(dataRootPath, "logs"));
        _coalescingRecovery = new(catalog, state, _runner, _log);
        _conflictActions = conflictActions;
        _rootLabelJournalRecovery = rootLabelJournal;
        _rootLabelAdmission = rootLabelAdmission;
        if (conflictActions is not null) _deletionRecovery = new(catalog, conflictActions.ResumeConflictDeletionAsync, router, mayDispatch, _runner, _log);
        if (conflictActions is not null) _localRemovalRecovery = new(catalog, conflictActions.ResumeConflictLocalRemovalAsync, router, mayDispatch, _runner, _log, localOnly: true);
        if (conflictActions is not null) _keepBothRecovery = new(catalog, conflictActions.ResumeConflictKeepBothAsync, router, mayDispatch, _runner, _log, namespaceWork);
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
        {
            _remoteObservationRecovery = new(catalog, router, stats, mayDispatch, _scheduler, _log, conflicts, notifications, namespaceWork, namespaceExecution);
            if (fileSystem is not null && namespaceActor is not null && namespaceExecution is not null &&
                namespaceWork is not null && mutations is not null && directories is not null)
            {
                _directoryMoveAdmission = new(catalog, state, router, fileSystem,
                    new(fileSystem, state, catalog, router, namespaceExecution, namespaceActor), directories);
                _directoryMoveRecovery = new(catalog, state, router, feed, mutations, directories,
                    new(fileSystem, state, catalog, router, namespaceActor, namespaceExecution));
            }
        }
        _completion = completion ?? throw new ArgumentNullException(nameof(completion));
        _source = new MirrorPulseJournalUploadSource(feed, router, catalog, mayDispatch, _completion, namespaceWork, retiredSources,
            rootLabelJournal: rootLabelJournal, rootLabelAdmission: rootLabelAdmission);
    }

    public async ValueTask StartAsync(CancellationToken cancellationToken = default)
    {
        if (_loop is not null)
        {
            throw new InvalidOperationException("The local journal upload pump has already started.");
        }

        // CfSharp owns one shared feed per filesystem. Recovery or another Host
        // component may already have started that owner before the pump attaches.
        if (!_feed.IsStarted)
        {
            await _feed.StartAsync(cancellationToken).ConfigureAwait(false);
            _ownsFeed = true;
        }
        if (ShellAvailability is not null) _source.MetadataObserved = QueueAvailabilityCheck;
        _loop = Task.Run(() => RunAsync(_shutdown.Token), CancellationToken.None);
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                bool dispatched;
                try
                {
                    if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
                    {
                        await RefreshHydratedFilesAsync(cancellationToken).ConfigureAwait(false);
                        await RefreshShellAvailabilityAsync(cancellationToken).ConfigureAwait(false);
                    }
                    dispatched = await _runner.RunCycleAsync(ReadPendingAsync,
                        DispatchAsync, ReportFailureAsync, cancellationToken).ConfigureAwait(false);
                    _cycleFailure = null;
                }
                catch (Exception error) when (error is not OutOfMemoryException && !cancellationToken.IsCancellationRequested)
                {
                    _cycleFailure = error is InvalidDataException ? "JournalIntegrityFailure" : "JournalCycleFailed";
                    if (error is InvalidDataException)
                    {
                        await LogFailureAsync("JournalIntegrityFailure", error, null, cancellationToken).ConfigureAwait(false);
                        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
                    }
                    dispatched = false;
                }
                if (!dispatched || !Health.Healthy)
                {
                    await _wake.WaitAsync(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async ValueTask<MirrorPulseJournalUploadBatch> ReadPendingAsync(CancellationToken cancellationToken)
    {
        await MirrorPulseJournalReadDiagnostics.AtStageAsync(MirrorPulseJournalReadStage.RootLabelRecovery, async () => await RecoverRootLabelJournalAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        _planningBatch = null;
        foreach (Guid original in _completedCoalescedOriginals) _runner.ClearRecoveredFault(original);
        _completedCoalescedOriginals.Clear();
        bool atomicJournalRecovery = await RecoverAtomicDirectoryJournalAsync(cancellationToken).ConfigureAwait(false);
        bool journalMoveRecovery = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) &&
            await RecoverJournalDirectoryMovesAsync(cancellationToken).ConfigureAwait(false);
        if (_deletionRecovery is not null) await MirrorPulseJournalReadDiagnostics.AtStageAsync(MirrorPulseJournalReadStage.ConflictDeletionRecovery, async () => await _deletionRecovery.RepairAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        if (_localRemovalRecovery is not null) await MirrorPulseJournalReadDiagnostics.AtStageAsync(MirrorPulseJournalReadStage.LocalRemovalRecovery, async () => await _localRemovalRecovery.RepairAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        if (_keepBothRecovery is not null) await MirrorPulseJournalReadDiagnostics.AtStageAsync(MirrorPulseJournalReadStage.KeepBothRecovery, async () => await _keepBothRecovery.RepairAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) && _conflictActions is not null && _namespaceWork is not null)
            await MirrorPulseJournalReadDiagnostics.AtStageAsync(MirrorPulseJournalReadStage.KeepRemotePreparationRecovery,
                () => RecoverKeepRemotePreparationsAsync(_conflictActions, _namespaceWork, cancellationToken)).ConfigureAwait(false);
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) && _remoteObservationRecovery is not null)
            await MirrorPulseJournalReadDiagnostics.AtStageAsync(MirrorPulseJournalReadStage.ConflictRemoteObservationRecovery,
                async () =>
                {
                    if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)) throw new PlatformNotSupportedException();
                    await _remoteObservationRecovery.RepairAsync(cancellationToken).ConfigureAwait(false);
                }).ConfigureAwait(false);
        await MirrorPulseJournalReadDiagnostics.AtStageAsync(MirrorPulseJournalReadStage.CoalescingRecovery, async () => await _coalescingRecovery.RepairAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        var recovery = new MirrorPulseMutationProjectionRecovery(_catalog);
        IReadOnlyList<Guid> repaired = await MirrorPulseJournalReadDiagnostics.AtStageAsync(MirrorPulseJournalReadStage.MutationProjectionRecovery, () => recovery.RepairAsync(async (operationId, token) =>
        {
            await using ICloudStateTransaction transaction = await _state.OpenStore.BeginTransactionAsync(token).ConfigureAwait(false);
            bool pending = await transaction.Operations.GetAsync(operationId, token).ConfigureAwait(false) is not null;
            await transaction.RollbackAsync(token).ConfigureAwait(false);
            return pending;
        }, ProjectAcceptedAsync, cancellationToken)).ConfigureAwait(false);
        foreach (Guid operationId in repaired) _runner.ClearRecoveredFault(operationId);
        IReadOnlyList<RootId> deferred = await MirrorPulseJournalReadDiagnostics.AtStageAsync(MirrorPulseJournalReadStage.RescanDecision, async () => await _catalog.ReadDeferredRescanRootsAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        HashSet<RootId> pendingRoots = (await MirrorPulseJournalReadDiagnostics.AtStageAsync(MirrorPulseJournalReadStage.RescanDecision, async () => await _catalog.ReadNamespaceDispatchFencedRootsAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false)).ToHashSet();
        bool enabledDeferredRoot = _router.Registrations.Any(root => root.State == RootRegistrationState.Active &&
            _mayDispatch(root.InstanceId) && deferred.Contains(root.RootId) && !pendingRoots.Contains(root.RootId));
        bool mandatoryRescan = _source.RequiresFullRescan ||
            await MirrorPulseJournalReadDiagnostics.AtStageAsync(MirrorPulseJournalReadStage.RescanDecision, async () => await _catalog.ReadFullRescanAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false) is not null;
        // Acknowledging the last metadata row can empty the feed before
        // all shell requests have run. Do not wait for an unrelated native
        // notification to drain the next batch or schedule a retry.
        bool shellWork = _availabilityWork is not null || !_availabilityOrder.IsEmpty;
        MirrorPulseJournalUploadBatch batch = mandatoryRescan ? new([], 0, true) :
            await MirrorPulseJournalReadDiagnostics.AtStageAsync(MirrorPulseJournalReadStage.JournalSource, async () => shellWork || enabledDeferredRoot || atomicJournalRecovery || journalMoveRecovery
                ? await _source.ReadBeforeRequestedRescanAsync(cancellationToken).ConfigureAwait(false)
                : await _source.ReadPendingAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        // A requested scan must not project a moved original before its authoritative
        // Create/edit/Move history has retained and settled its own effect identities.
        // Feed loss and an already-started full scan keep their mandatory recovery path.
        if (!batch.RequiresFullRescan && enabledDeferredRoot && !MustDrainOriginalsBeforeRequestedRescan(batch, _router, _mayDispatch, pendingRoots))
            batch = new([], 0, true);
        if (!batch.RequiresFullRescan) { _planningBatch = batch; return batch; }
        foreach (RootRegistration root in _router.Registrations)
            await _catalog.SaveInstanceRuntimeStateAsync(new(root.InstanceId, "Reconciling", true, null), cancellationToken).ConfigureAwait(false);
        if (_rescan is null) throw new NotSupportedException("The Host requires a full rescan service.");
        await MirrorPulseJournalReadDiagnostics.AtStageAsync(MirrorPulseJournalReadStage.FullRescan, async () => await _rescan.RunAsync(new MirrorPulseLocalChangeSignal(true), cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
        _source.ClearFullRescanRequest();
        return new([], 0, false);
    }

    internal static bool MustDrainOriginalsBeforeRequestedRescan(MirrorPulseJournalUploadBatch batch,
        MirrorPulseRootRouter router, Func<InstanceId, bool> mayDispatch, IReadOnlySet<RootId> fencedRoots)
    {
        if (batch.ScanInProgress || batch.PlanningInProgress || batch.AdmissionInProgress || batch.ReadyCommands.Count != 0) return true;
        if (batch.PendingRoutes is null) return batch.DeferredCount != 0;
        return batch.PendingRoutes.Any(route => mayDispatch(route.InstanceId) &&
            router.GetRegistration(route.InstanceId, route.RootKey) is { State: RootRegistrationState.Active } root &&
            !fencedRoots.Contains(root.RootId));
    }

    private async ValueTask ProjectRescanAsync(Guid generation, CancellationToken cancellationToken)
    {
        IReadOnlyList<MirrorPulseRootRescanRequest> captured = await _catalog.ReadCapturedRootRescanRequestsAsync(generation, cancellationToken).ConfigureAwait(false);
        HashSet<RootId> pendingRoots = (await _catalog.ReadNamespaceDispatchFencedRootsAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
        foreach (RootRegistration root in _router.Registrations.Where(root => root.State == RootRegistrationState.Active &&
            _mayDispatch(root.InstanceId) && !pendingRoots.Contains(root.RootId)))
        {
            MirrorPulseRootRescanRequest? request = captured.SingleOrDefault(candidate => candidate.RootId == root.RootId);
            if (request is not null)
                await _catalog.CompleteRootRescanAsync(root.RootId, request.Generation, cancellationToken).ConfigureAwait(false);
        }
        IReadOnlyList<RootId> deferred = await _catalog.ReadDeferredRescanRootsAsync(cancellationToken).ConfigureAwait(false);
        foreach (var roots in _router.Registrations.GroupBy(root => root.InstanceId))
            await _catalog.SaveInstanceRuntimeStateAsync(new(roots.Key, _mayDispatch(roots.Key) ? "Connected" : "Offline",
                roots.Any(root => deferred.Contains(root.RootId)), DateTimeOffset.UtcNow), cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask ProjectAcceptedAsync(MirrorPulseMutationRecord record, CancellationToken cancellationToken) =>
        await _catalog.SaveInstanceRuntimeStateAsync(new(record.Intent.InstanceId, "Connected", false, DateTimeOffset.UtcNow),
            cancellationToken).ConfigureAwait(false);

    private async ValueTask<bool> DispatchAsync(MirrorPulseWorkerChangeCommand command, CancellationToken cancellationToken)
    {
        RootRegistration root = _router.GetRegistration(command.InstanceId, command.RootKey);
        MirrorPulseNamespaceWorkAdmission.WorkLease? admission = null;
        if (_namespaceWork is not null && !_namespaceWork.TryEnter([root.RootId], out admission)) return false;
        using (admission)
            return await _scheduler.RunAsync(command.InstanceId, token => DispatchCoreAsync(command, token), cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<bool> RequireMemberAsync(MirrorPulseWorkerChangeCommand command, string relative,
        string? previous, CancellationToken token, IReadOnlyList<MirrorPulseWorkerChangeCommand>? moves = null)
    {
        if (_review is null) return true;
        var root = _router.GetRegistration(command.InstanceId, command.RootKey);
        string? from = previous is null ? null : root.DirectoryName + "/" + previous.Replace('\\', '/');
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) && _discovery is not null &&
            command is { Kind: MirrorPulseWorkerChangeKind.Create, ItemId: not null })
        {
            CloudItem item = command.IsDirectory ? _fileSystem!.GetDirectory(relative) : _fileSystem!.GetFile(relative);
            var current = await item.InspectAsync(token).ConfigureAwait(false);
            if (current is { Exists: true, IsPlaceholder: false, LocalBinding: { } binding })
                await _discovery.TryDiscoverAsync(relative, binding, command, _stats, token, command.IsDirectory).ConfigureAwait(false);
            // A pre-publication rename has no remote move. Only an exact final local birth
            // belonging to this Create may use its current registered position.
            if (from is not null && current.LocalBinding is { } local &&
                await _catalog.ReadNamespaceMemberByBindingAsync(new(local.VolumeSerialNumber, local.SyncRootFileId, local.LocalFileId), token).ConfigureAwait(false)
                    is { Origin: MirrorPulseNamespaceMemberOrigin.ProtectedBirth } member &&
                await _catalog.ReadNamespaceBirthAsync(member.OriginId, token).ConfigureAwait(false) is
                { Origin: MirrorPulseNamespaceBirthOrigin.LocalDiscovery } birth && birth.RelativePath == relative &&
                await _catalog.ReadNamespaceBirthPlanAsync(member.OriginId, token).ConfigureAwait(false) is { } plan && plan.ItemId == command.ItemId)
                from = null;
        }
        var result = await _review.ReviewAsync(root.RootId, relative, command.IsDirectory, from, token, command, _state.OpenStore, moves).ConfigureAwait(false);
        if (result == NamespaceReviewResult.MemberVerified) return true;
        await LogDispatchBoundaryAsync(command, result.ToString(), null, token).ConfigureAwait(false);
        await _catalog.SaveBlockedLocalOperationAsync(new(command.OperationId, command.InstanceId, relative,
            MirrorPulseLocalOperationBlockReason.NamespaceIdentityReviewRequired, command.ObservedAt), token).ConfigureAwait(false);
        return false;
    }

    private async ValueTask<bool> DispatchCoreAsync(
        MirrorPulseWorkerChangeCommand command,
        CancellationToken cancellationToken)
    {
        if (!await MirrorPulseJournalDispatchReadiness.MayDispatchAsync(command, _router, _catalog, _mayDispatch, cancellationToken).ConfigureAwait(false))
            return false;
        if (_completedCoalescedOriginals.Contains(command.OperationId)) return true;
        if (_discovery is not null && !command.IsDirectory &&
            command.Kind is MirrorPulseWorkerChangeKind.Create or MirrorPulseWorkerChangeKind.ContentUpdate)
        {
            // Leave an actively written file in the original journal. Do not reserve a
            // namespace birth, persist a hash, or hold up independent files on this root.
            string path = _router.ResolveUploadPath(command.InstanceId, command.RootKey, command.RelativePath);
            if (File.Exists(path))
            {
                if (IsActiveWordStage(path)) return false;
                if (IsOfficeOwnerFile(path) && (File.GetAttributes(path) & FileAttributes.Hidden) != 0) return false;
                var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(path);
                if (age >= TimeSpan.Zero && age < TimeSpan.FromMilliseconds(500)) return false;
            }
        }
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) &&
            await TryDispatchJournalDirectoryMoveAsync(command, cancellationToken).ConfigureAwait(false) is { } directoryMove) return directoryMove;
        if (await TryDispatchAtomicDirectoryAsync(command, cancellationToken).ConfigureAwait(false) is { } atomic) return atomic;
        var retry = await _catalog.ReadSingleUploadRetryAsync(command.OperationId, cancellationToken).ConfigureAwait(false);
        if (retry is null && await TryReconcileTransientCreationAsync(command, cancellationToken).ConfigureAwait(false) is { } reconciled)
            return reconciled;
        if (retry is null && await TryDispatchCoalescedAsync(command, cancellationToken).ConfigureAwait(false) is { } coalesced) return coalesced;
        if (command.Kind is MirrorPulseWorkerChangeKind.Move or MirrorPulseWorkerChangeKind.Delete ||
            command.IsDirectory && command.Kind == MirrorPulseWorkerChangeKind.Create)
        {
            if (_mutations is null)
            {
                await _catalog.SaveBlockedLocalOperationAsync(new(command.OperationId, command.InstanceId,
                    command.RelativePath, command.Kind == MirrorPulseWorkerChangeKind.Create
                        ? MirrorPulseLocalOperationBlockReason.UnsupportedDirectoryCreate : MirrorPulseLocalOperationBlockReason.UnsupportedChangeKind,
                    command.ObservedAt), cancellationToken).ConfigureAwait(false);
                return false;
            }

            return await DispatchMutationAsync(command, cancellationToken).ConfigureAwait(false);
        }

        if (command.IsDirectory || command.Kind is not
            (MirrorPulseWorkerChangeKind.Create or MirrorPulseWorkerChangeKind.ContentUpdate))
        {
            return false;
        }

        string? syncRootRelativePath = null;
        string dispatchPhase = "ResolvePath";
        try
        {
            string localPath = _router.ResolveUploadPath(command.InstanceId,
                command.RootKey, command.RelativePath);
            syncRootRelativePath = Path.GetRelativePath(_syncRootPath, localPath)
                .Replace(Path.DirectorySeparatorChar, '/');
            dispatchPhase = "RecoverIntent";
            if (await CheckPreviousMutationAsync(command, cancellationToken).ConfigureAwait(false)) return true;
            if (!File.Exists(localPath))
            {
                await LogDispatchBoundaryAsync(command, "MissingLocalContent", null, cancellationToken).ConfigureAwait(false);
                return false;
            }
            if (!await RequireMemberAsync(command, syncRootRelativePath, null, cancellationToken).ConfigureAwait(false)) return false;
            dispatchPhase = "ResolveRevision";
            string? revision = await MirrorPulseJournalUploadRevisionGuard.ResolveAsync(
                _state.OpenStore, _stats, command, syncRootRelativePath,
                cancellationToken: cancellationToken, selectedConflict: retry?.Intent)
                .ConfigureAwait(false);
            if (_fileSystem is null) throw new NotSupportedException("Journal content uploads require the Cloud Files confirmation owner.");
            dispatchPhase = "InspectBinding";
            CloudItemSnapshot observed = await _fileSystem.GetFile(syncRootRelativePath).InspectAsync(cancellationToken).ConfigureAwait(false);
            if (retry is null && MirrorPulseJournalContentPolicy.IsAcceptedObservation(observed, _router.GetRegistration(command.InstanceId, command.RootKey), revision))
            {
                // None tracks data writes. This current native state, owned identity
                // and mutually acknowledged remote baseline identify an observation
                // with no pending content change. Do not mark or suppress a window:
                // a later real write clears InSync and has its own journal operation.
                dispatchPhase = "AcknowledgeObservedContent";
                if (command.ItemId is null && await TrySettleUnboundWritesAsync(command, observed, revision!,
                    syncRootRelativePath, cancellationToken).ConfigureAwait(false)) return true;
                await new MirrorPulseJournalAcceptedObservationAcknowledgement(_state, _completion, _log).AcknowledgeAsync(
                    command, _router.GetRegistration(command.InstanceId, command.RootKey), observed, revision, cancellationToken).ConfigureAwait(false);
                return true;
            }
            dispatchPhase = "OpenContent";
            await using var content = new FileStream(localPath, FileMode.Open, FileAccess.Read,
                FileShare.Read, 64 * 1024, FileOptions.Asynchronous);
            dispatchPhase = "InspectBinding";
            CloudFile uploadFile = _fileSystem.GetFile(syncRootRelativePath);
            MirrorPulseUploadBinding binding = await _contentConfirmation.CaptureUploadBindingAsync(uploadFile,
                await uploadFile.InspectAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
            dispatchPhase = "HashContent";
            string hash = Convert.ToHexString(await SHA256.HashDataAsync(content, cancellationToken).ConfigureAwait(false));
            content.Position = 0;
            dispatchPhase = "ExecuteRemote";
            await _mutationExecutor.ExecuteAsync(Intent(command, revision, content.Length, hash, binding), async token =>
                await _uploads.UploadAsync(new MirrorPulseWorkerUploadRequest(command.InstanceId, command.RelativePath,
                    revision, content, content.Length, command.OperationId, hash, command.RootKey), token).ConfigureAwait(false),
                async (accepted, token) =>
                {
                    await content.DisposeAsync().ConfigureAwait(false);
                    await AcknowledgeAsync(command.OperationId, accepted, token).ConfigureAwait(false);
                }, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (MirrorPulseUploadConflictException conflict)
        {
            await LogDispatchBoundaryAsync(command, dispatchPhase, conflict, cancellationToken).ConfigureAwait(false);
            return await DeferConflictAsync(command, syncRootRelativePath!,
                conflict.ExpectedRevision, conflict.ActualRevision, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (MirrorPulseWorkerMutationConflictException conflict)
        {
            await LogDispatchBoundaryAsync(command, dispatchPhase, conflict, cancellationToken).ConfigureAwait(false);
            return await DeferConflictAsync(command, syncRootRelativePath!,
                conflict.ExpectedRevision, conflict.ActualRevision, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await LogDispatchBoundaryAsync(command, dispatchPhase, exception, cancellationToken).ConfigureAwait(false);
            if (exception is MirrorPulseJournalAcknowledgementException) throw;
            await _completion.DeferFailedUploadAsync(command.OperationId, DateTimeOffset.UtcNow,
                cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    private async Task LogDispatchBoundaryAsync(MirrorPulseWorkerChangeCommand command, string phase,
        Exception? exception, CancellationToken token)
    {
        try
        {
            var fields = new List<LogField>
            {
                new("operationId", command.OperationId.ToString("D")), new("kind", command.Kind.ToString()),
                new("dispatchPhase", phase), new("hasItemReference", (command.ItemId is not null).ToString()),
                new("failureCategory", exception is null ? "IO" : SafeDiagnosticPolicy.ClassifyFailure(exception.GetBaseException())),
                new("hresult", (exception?.GetBaseException().HResult ?? 0).ToString("X8", System.Globalization.CultureInfo.InvariantCulture)),
            };
            if (exception?.GetBaseException() is MirrorPulseUploadConflictException upload)
                fields.Add(new("uploadConflictBoundary", upload.Boundary.ToString()));
            else if (exception?.GetBaseException() is MirrorPulseWorkerMutationConflictException)
                fields.Add(new("uploadConflictBoundary", "WorkerRejected"));
            if (exception?.GetBaseException() is AdapterWorkerOperationException worker)
                fields.Add(new("workerFailureCode", worker.FailureCode));
            await _log.WriteAsync(new(LogLevel.Warning, "CloudFiles.Upload", "JournalDispatchBoundary", DateTimeOffset.UtcNow,
                fields), token).ConfigureAwait(false);
        }
        catch (Exception loggingFailure) when (loggingFailure is not OperationCanceledException) { }
    }

    private async ValueTask<bool> MatchesRescanDirectoryAsync(MirrorPulseWorkerChangeCommand command, string path,
        CloudItemSnapshot snapshot, MirrorPulseWorkerDirectoryEntry remote, CancellationToken token)
    {
        var root = _router.GetRegistration(command.InstanceId, command.RootKey);
        if (snapshot.LocalBinding is not { } binding ||
            !MirrorPulseJournalContentPolicy.IsAcceptedDirectoryObservation(snapshot, root, remote.RemoteId)) return false;
        var member = await _catalog.ReadNamespaceMemberByBindingAsync(
            new(binding.VolumeSerialNumber, binding.SyncRootFileId, binding.LocalFileId), token).ConfigureAwait(false);
        if (member is not { IsDirectory: true } || member.RootId != root.RootId) return false;
        var current = await _catalog.ReadNamespaceMemberIdentityAsync(member.MemberId, token).ConfigureAwait(false);
        if (current.AcceptanceOperationId is not { } id || current.ItemId != snapshot.ItemId || current.RemoteId != snapshot.RemoteId) return false;
        var proof = await _catalog.ReadDirectoryAcceptanceAsync(id, token).ConfigureAwait(false);
        if (proof is null || proof.MemberId != member.MemberId || proof.LocalObject != member.LocalObject ||
            proof.RelativePath != path || proof.AcceptedItemId != current.ItemId || proof.AcceptedRevision != snapshot.RemoteRevision) return false;
        var record = await _catalog.ReadMutationAsync(id, token).ConfigureAwait(false);
        if (record is not
            {
                State: MirrorPulseMutationState.Acknowledged, Intent.Origin: MirrorPulseMutationOrigin.Rescan,
                Intent.Kind: MirrorPulseWorkerChangeKind.Create
            } || record.UpdatedAt < command.ObservedAt ||
            record.Intent.RelativePath != command.RelativePath || record.Intent.RootKey != command.RootKey ||
            record.Intent.InstanceId != command.InstanceId) return false;
        await using var tx = await _state.OpenStore.BeginTransactionAsync(token).ConfigureAwait(false);
        var original = await tx.Operations.GetAsync(command.OperationId, token).ConfigureAwait(false);
        await tx.RollbackAsync(token).ConfigureAwait(false);
        return original is { Kind: CloudStateOperationKind.Create, ItemId: null } && original.Sequence == command.Sequence;
    }

    private async ValueTask<bool> DispatchMutationAsync(
        MirrorPulseWorkerChangeCommand command,
        CancellationToken cancellationToken)
    {
        string localPath = _router.ResolveUploadPath(command.InstanceId,
            command.RootKey, command.RelativePath);
        string syncRootRelativePath = Path.GetRelativePath(_syncRootPath, localPath)
            .Replace(Path.DirectorySeparatorChar, '/');
        try
        {
            if (await CheckPreviousMutationAsync(command, cancellationToken).ConfigureAwait(false)) return true;
            if (command.Kind != MirrorPulseWorkerChangeKind.Delete &&
                !await RequireMemberAsync(command, syncRootRelativePath, command.PreviousRelativePath, cancellationToken).ConfigureAwait(false))
                return false;
            string? revision;
            if (command.IsDirectory && command.Kind == MirrorPulseWorkerChangeKind.Create)
            {
                if (!Directory.Exists(localPath)) return false;
                if (_fileSystem is null) throw new NotSupportedException("Directory projection requires the Cloud Files owner.");
                MirrorPulseWorkerDirectoryEntry? observedRemote = await _readback.ReadMetadataAsync(Intent(command, null), cancellationToken).ConfigureAwait(false);
                if (observedRemote is { IsDeleted: false } && string.Equals(observedRemote.ItemKind, "Directory", StringComparison.OrdinalIgnoreCase) &&
                    MirrorPulseJournalContentPolicy.IsAcceptedDirectoryObservation(
                        await _fileSystem.GetDirectory(syncRootRelativePath).InspectAsync(cancellationToken).ConfigureAwait(false),
                        _router.GetRegistration(command.InstanceId, command.RootKey), observedRemote.RemoteId))
                {
                    if (command.ItemId is null && _review is not null)
                    {
                        // A notification predating discovery has no item to rebind.
                        // Settle only this observation, keeping the verified rescan revision.
                        var directory = await _fileSystem.GetDirectory(syncRootRelativePath).InspectAsync(cancellationToken).ConfigureAwait(false);
                        if (!await MatchesRescanDirectoryAsync(command, syncRootRelativePath, directory, observedRemote, cancellationToken).ConfigureAwait(false))
                            return false;
                        await _completion.AcknowledgeSuccessfulUploadAsync(command.OperationId, null, cancellationToken).ConfigureAwait(false);
                        return true;
                    }
                    // A complete rescan already accepted this owned namespace.
                    // Persist the observed result without another remote create.
                    await _mutationExecutor.ExecuteAsync(Intent(command, null),
                        _ => ValueTask.FromResult<string?>(observedRemote.RemoteRevision),
                        (accepted, token) => AcknowledgeAsync(command.OperationId, accepted, token), cancellationToken).ConfigureAwait(false);
                    return true;
                }
                await _mutationExecutor.ExecuteAsync(Intent(command, null), async token =>
                    await _mutations!.CreateDirectoryAsync(new(command.InstanceId, command.RootKey,
                        command.RelativePath, command.OperationId), token).ConfigureAwait(false),
                    (accepted, token) => AcknowledgeAsync(command.OperationId, accepted, token), cancellationToken).ConfigureAwait(false);
                return true;
            }
            if (command.Kind == MirrorPulseWorkerChangeKind.Delete)
            {
                // Reconciliation above can finish a previously started effect.
                // An ordinary feed entry alone cannot authorize a new deletion.
                if (await TrySettleLooseFileAsync(command, syncRootRelativePath, cancellationToken).ConfigureAwait(false))
                    return true;
                return await HoldLocalDeletionAsync(command, cancellationToken).ConfigureAwait(false);
            }

            if (string.IsNullOrWhiteSpace(command.PreviousRelativePath))
            {
                return false;
            }

            revision = await MirrorPulseJournalUploadRevisionGuard.ResolveAsync(
                _state.OpenStore, _stats, command, syncRootRelativePath,
                remoteStatPath: command.PreviousRelativePath,
                cancellationToken: cancellationToken, remoteStatRootKey: command.PreviousRootKey).ConfigureAwait(false);
            await _mutationExecutor.ExecuteAsync(Intent(command, revision), async token =>
                await _mutations!.MoveAsync(new MirrorPulseWorkerMoveRequest(command.InstanceId,
                    command.PreviousRelativePath, command.RelativePath, revision, command.IsDirectory, command.OperationId,
                    command.PreviousRootKey ?? command.RootKey, command.RootKey), token).ConfigureAwait(false),
                (accepted, token) => AcknowledgeAsync(command.OperationId, accepted, token), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (MirrorPulseUploadConflictException conflict)
        {
            return await DeferConflictAsync(command, syncRootRelativePath,
                conflict.ExpectedRevision, conflict.ActualRevision, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (MirrorPulseWorkerMutationConflictException conflict)
        {
            return await DeferConflictAsync(command, syncRootRelativePath,
                conflict.ExpectedRevision, conflict.ActualRevision, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (NotSupportedException) when (command.IsDirectory && command.Kind == MirrorPulseWorkerChangeKind.Create)
        {
            await _catalog.SaveBlockedLocalOperationAsync(new(command.OperationId, command.InstanceId,
                command.RelativePath, MirrorPulseLocalOperationBlockReason.UnsupportedDirectoryCreate,
                command.ObservedAt), cancellationToken).ConfigureAwait(false);
            await _completion.DeferFailedUploadAsync(command.OperationId, DateTimeOffset.UtcNow,
                cancellationToken).ConfigureAwait(false);
            return false;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (exception is MirrorPulseJournalAcknowledgementException) throw;
            await _completion.DeferFailedUploadAsync(command.OperationId, DateTimeOffset.UtcNow,
                cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    private async ValueTask<bool> DeferConflictAsync(
        MirrorPulseWorkerChangeCommand command,
        string syncRootRelativePath,
        string? expectedRevision,
        string? actualRevision,
        CancellationToken cancellationToken)
    {
        var record = new MirrorPulseConflictRecord(command.OperationId,
            command.InstanceId, command.OperationId.ToString("D"),
            syncRootRelativePath, MirrorPulseConflictReason.StaleRemoteRevision,
            MirrorPulseVersionComparison.Diverged, expectedRevision,
            actualRevision, DateTimeOffset.UtcNow);
        if (await _catalog.ReadSingleUploadRetryAsync(command.OperationId, cancellationToken).ConfigureAwait(false) is { } retry)
            await _catalog.SettleSingleUploadRetryAsync(retry, record, cancellationToken).ConfigureAwait(false);
        else
            await _catalog.SaveUploadConflictAsync(record, cancellationToken).ConfigureAwait(false);
        _conflicts?.Upsert(record);
        if (_notifications is not null)
        {
            try
            {
                await _notifications.NotifyAsync(record, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Notification delivery cannot turn a durable conflict into an upload retry.
            }
        }
        await _completion.DeferFailedUploadAsync(command.OperationId, DateTimeOffset.UtcNow,
            cancellationToken).ConfigureAwait(false);
        return false;
    }

    private async ValueTask AcknowledgeAsync(Guid operationId, string? revision, CancellationToken cancellationToken,
        bool acknowledgeJournal = true, Guid? originalItemId = null)
    {
        string phase = "ReadIntent";
        try
        {
            MirrorPulseMutationRecord record = await _catalog.ReadMutationAsync(operationId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException("The accepted mutation intent disappeared.");
            if (record.Intent.IsDirectory && record.Intent.Kind == MirrorPulseWorkerChangeKind.Create)
                await ProjectDirectoryAsync(record, revision, originalItemId, cancellationToken).ConfigureAwait(false);
            if (!record.Intent.IsDirectory && (record.Intent.Kind is MirrorPulseWorkerChangeKind.Create or MirrorPulseWorkerChangeKind.ContentUpdate ||
                record.Intent.Kind == MirrorPulseWorkerChangeKind.Move && record.Intent.Origin == MirrorPulseMutationOrigin.CoalescedJournal && record.Intent.UploadBinding is not null))
            {
                if (record.Intent.UploadBinding is null)
                {
                    await _catalog.SaveBlockedLocalOperationAsync(new(operationId, record.Intent.InstanceId, record.Intent.RelativePath,
                        MirrorPulseLocalOperationBlockReason.MissingUploadBinding, DateTimeOffset.UtcNow), cancellationToken).ConfigureAwait(false);
                    throw new MirrorPulseMutationAmbiguousException("The historical journal upload has no upload-time binding.");
                }
                if (_fileSystem is null) throw new NotSupportedException("Content confirmation requires the Cloud Files owner.");
                MirrorPulseContentAcceptanceProof? proof = await _catalog.ReadContentAcceptanceProofAsync(operationId, cancellationToken).ConfigureAwait(false);
                if (proof is null)
                {
                    phase = "ReadMetadata";
                    MirrorPulseWorkerDirectoryEntry remote = await _readback.ReadMetadataAsync(record.Intent, cancellationToken).ConfigureAwait(false)
                        ?? throw new FileNotFoundException("The accepted remote file has no metadata.");
                    phase = "ValidateMetadata";
                    if (remote.IsDeleted || !string.Equals(remote.ItemKind, "File", StringComparison.OrdinalIgnoreCase) || remote.RemoteRevision != revision)
                        throw new MirrorPulseMutationAmbiguousException("Remote metadata does not match the accepted upload.");
                    CloudPlaceholderIdentity identity = await _router.CreateCurrentFileIdentityAsync(record.Intent.InstanceId, record.Intent.RootKey, remote.RemoteId, revision, cancellationToken).ConfigureAwait(false);
                    proof = new(operationId, record.Intent.UploadBinding, identity.ItemId, identity.RemoteId, revision,
                        record.Intent.ContentLength!.Value, record.Intent.ContentSha256!);
                    phase = "SaveProof";
                    await _catalog.SaveContentAcceptanceProofAsync(proof, cancellationToken).ConfigureAwait(false);
                }
                string localPath = _router.ResolveUploadPath(record.Intent.InstanceId, record.Intent.RootKey, record.Intent.RelativePath);
                string relative = Path.GetRelativePath(_syncRootPath, localPath).Replace(Path.DirectorySeparatorChar, '/');
                phase = "ConfirmContent";
                MirrorPulseContentConfirmationReceipt receipt = await _contentConfirmation.ConfirmAsync(
                    _fileSystem.GetFile(relative), proof, cancellationToken).ConfigureAwait(false);
                if (!receipt.MayAcknowledge)
                    throw new MirrorPulseMutationAmbiguousException($"Local journal content confirmation requires recovery ({receipt.Outcome}).");
            }
            phase = "AcknowledgeFeed";
            if (acknowledgeJournal)
                await _completion.AcknowledgeSuccessfulUploadAsync(operationId, revision, cancellationToken).ConfigureAwait(false);
            phase = "ProjectProduct";
            await ProjectAcceptedAsync(record, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            try
            {
                await _log.WriteAsync(new(LogLevel.Warning, "CloudFiles.Upload", "JournalAcknowledgementFailed", DateTimeOffset.UtcNow,
                    [new("operationId", operationId.ToString("D")), new("acknowledgementPhase", phase),
                     new("failureCategory", SafeDiagnosticPolicy.ClassifyFailure(exception.GetBaseException())),
                     new("hresult", exception.GetBaseException().HResult.ToString("X8", System.Globalization.CultureInfo.InvariantCulture))]), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception logException) when (logException is not OperationCanceledException) { }
            throw new MirrorPulseJournalAcknowledgementException("The accepted Worker result could not be acknowledged.", exception);
        }
    }

    private async ValueTask ProjectDirectoryAsync(MirrorPulseMutationRecord record, string? revision, Guid? originalItemId, CancellationToken cancellationToken)
    {
        if (_fileSystem is null) throw new NotSupportedException("Directory projection requires the Cloud Files owner.");
        MirrorPulseWorkerDirectoryEntry remote = await _readback.ReadMetadataAsync(record.Intent, cancellationToken).ConfigureAwait(false)
            ?? throw new MirrorPulseMutationAmbiguousException("The accepted directory has no remote metadata.");
        await _directoryConfirmation.ConfirmAsync(_fileSystem, record, remote, revision, originalItemId, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<bool> HoldLocalDeletionAsync(MirrorPulseWorkerChangeCommand command, CancellationToken token)
    {
        await _catalog.SaveBlockedLocalOperationAsync(new(command.OperationId, command.InstanceId, command.RelativePath,
            MirrorPulseLocalOperationBlockReason.LocalDeletionReviewRequired, command.ObservedAt), token).ConfigureAwait(false);
        return false;
    }

    private async ValueTask<bool> CheckPreviousMutationAsync(MirrorPulseWorkerChangeCommand command, CancellationToken cancellationToken)
    {
        MirrorPulseMutationRecord? record = await _catalog.ReadMutationAsync(command.OperationId, cancellationToken).ConfigureAwait(false);
        if (record is not null) RequireDeletionObject(record, command);
        if (record is null || record.State == MirrorPulseMutationState.Prepared) return false;
        if (record.State == MirrorPulseMutationState.Acknowledged) return true;
        await _mutationExecutor.ReconcileAsync(record, _readback.VerifyAsync,
            (revision, token) => AcknowledgeAsync(command.OperationId, revision, token), cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static void RequireDeletionObject(MirrorPulseMutationRecord record, MirrorPulseWorkerChangeCommand command)
    {
        if (record.Intent.JournalItemId is { } original && original != command.ItemId)
            throw new InvalidDataException("The journal Delete changed its original public object identity.");
    }

    private static MirrorPulseMutationIntent Intent(MirrorPulseWorkerChangeCommand command, string? revision,
        long? length = null, string? hash = null, MirrorPulseUploadBinding? binding = null) => new(command.OperationId, command.InstanceId, command.RootKey,
            command.Kind, command.RelativePath, command.PreviousRelativePath, command.IsDirectory, revision,
            length, hash, MirrorPulseMutationOrigin.Journal, binding,
            command.PreviousRootKey == command.RootKey ? null : command.PreviousRootKey);

    private async ValueTask ReportFailureAsync(MirrorPulseWorkerChangeCommand? command, string code,
        Exception exception, CancellationToken cancellationToken)
    {
        await LogFailureAsync(code, exception, command, cancellationToken).ConfigureAwait(false);
        if (command is not null)
            await _catalog.SaveInstanceRuntimeStateAsync(new(command.InstanceId, "Journal failed", false, null, code),
                cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        _shutdown.Cancel();
        if (_loop is not null)
        {
            await _loop.ConfigureAwait(false);
        }

        if (_availabilityWork is not null)
        {
            try { await _availabilityWork.ConfigureAwait(false); }
            catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
        }
        if (_ownsFeed) await _feed.DisposeAsync().ConfigureAwait(false);
        if (_ownsScheduler) await _scheduler.DisposeAsync().ConfigureAwait(false);
        _wake.Dispose();
        _log.Dispose();
        _shutdown.Dispose();
    }

    private async ValueTask LogFailureAsync(string message, Exception exception,
        MirrorPulseWorkerChangeCommand? command, CancellationToken cancellationToken)
    {
        try
        {
            var fields = new List<LogField>
            {
                new("failureCategory", SafeDiagnosticPolicy.ClassifyFailure(exception)),
                new("hresult", exception.HResult.ToString("X8", System.Globalization.CultureInfo.InvariantCulture)),
            };
            if (exception.GetBaseException() is AdapterWorkerOperationException worker)
            {
                fields.Add(new("workerFailureCode", worker.FailureCode));
                if (worker.DirectoryPhase is { } phase)
                    fields.Add(new("workerDirectoryPhase", phase));
            }
            if (message is "JournalReadFailed" or "JournalIntegrityFailure" or "JournalDirectoryMoveRecoveryFailed")
            {
                fields.Add(new("journalReadStage", MirrorPulseJournalReadDiagnostics.Stage(exception).ToString()));
                fields.Add(new("journalReadFailureKind", MirrorPulseJournalReadDiagnostics.Kind(exception)));
                fields.Add(new("rootLabelFailureBoundary", MirrorPulseRootLabelFailureDiagnostics.Classify(exception).ToString()));
                if (exception is System.ComponentModel.Win32Exception native)
                    fields.Add(new("nativeErrorCode", native.NativeErrorCode.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }
            if (command is not null)
            {
                fields.Add(new("operationId", command.OperationId.ToString("D")));
                fields.Add(new("kind", command.Kind.ToString()));
                if (await _catalog.ReadMutationAsync(command.OperationId, cancellationToken).ConfigureAwait(false) is { } record)
                {
                    fields.Add(new("mutationState", record.State.ToString()));
                    fields.Add(new("proofPresent", (await _catalog.ReadContentAcceptanceProofAsync(command.OperationId, cancellationToken).ConfigureAwait(false) is not null).ToString()));
                }
                MirrorPulseContentConfirmationReceipt? receipt = await _catalog.ReadContentConfirmationReceiptAsync(
                    command.OperationId, cancellationToken).ConfigureAwait(false);
                if (receipt is not null)
                {
                    fields.Add(new("confirmationOutcome", receipt.Outcome.ToString()));
                    fields.Add(new("confirmationStage", receipt.Stage.ToString()));
                    fields.Add(new("nativeApplied", receipt.NativeApplied.ToString()));
                    fields.Add(new("nativeVerified", receipt.NativeConfirmationVerified.ToString()));
                    fields.Add(new("projectionCommitted", receipt.DurableProjectionCommitted.ToString()));
                }
            }

            await _log.WriteAsync(new LogEntry(LogLevel.Warning, "CloudFiles.Upload",
                message, DateTimeOffset.UtcNow, fields), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception logException) when (logException is not OperationCanceledException)
        {
            // Local diagnostics must not stop the durable upload pump.
        }
    }
}
