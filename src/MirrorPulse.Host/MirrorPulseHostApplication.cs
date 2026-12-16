using System.Text.Json;
using CfSharp;
using MirrorPulse.Adapter.Sdk;
using MirrorPulse.CloudFiles.CfSharp;
using MirrorPulse.Control.Compatibility;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Control.Dispatch;
using MirrorPulse.Control.Transport;
using MirrorPulse.Core;
using MirrorPulse.Core.CloudFiles;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Conflicts;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Diagnostics;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.Packaging;
using MirrorPulse.Core.Security;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.Host;

/// <summary>
/// Owns the complete non-UI Host composition for one current user.
/// </summary>
public sealed partial class MirrorPulseHostApplication : IAsyncDisposable
{
    private readonly MirrorPulseStoragePaths _paths;
    private readonly MirrorPulseConfigurationStore _configurationStore;
    private readonly SemaphoreSlim _settingsChanges = new(1, 1);
    private volatile MirrorPulseConfiguration _configuration;
    private readonly MirrorPulseHostLease _hostLease;
    private readonly MirrorPulseProductCatalog _catalog;
    private readonly MirrorPulseConflictCenter _conflictCenter;
    private readonly ConflictCommandExecutor _conflictCommands;
    private readonly MirrorPulseSystemNotificationPublisher _systemNotifications;
    private readonly AdapterInstanceProcessSupervisor _workers;
    private AdapterAuthorizationCoordinator? _adapterAuthorization;
    private readonly MirrorPulseNamespaceExecutionSession _namespaceExecution;
    private readonly MirrorPulseNamespaceActor _namespaceActor;
    private readonly MirrorPulseNamespaceWorkAdmission _namespaceWork;
    private readonly MirrorPulseCloudHostSession _session;
    private readonly MirrorPulseActiveRemotePoller _remotePoller;
    private readonly MirrorPulseInstanceScheduler _remoteScheduler;
    private volatile MirrorPulseAdapterTopology _topology;
    private MirrorPulseNetworkMonitor? _network;
    private readonly SemaphoreSlim _deploymentChanges = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private MirrorPulseAppStatusPipe? _statusPipe;
    private MirrorPulseControlPipeServer? _controlPipe;
    private Task? _serveTask;
    private MirrorPulseLifecycleState _state = MirrorPulseLifecycleState.Created;
    private DateTimeOffset _startedAt;
    private string? _requestedAction;
    private string? _startupPhase;
    private readonly TaskCompletionSource _startupReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _lifetimeDrained;
    private bool _disposed;

    private MirrorPulseHostApplication(
        MirrorPulseStoragePaths paths,
        MirrorPulseConfigurationStore configurationStore,
        MirrorPulseConfiguration configuration,
        MirrorPulseHostLease hostLease,
        MirrorPulseProductCatalog catalog,
        MirrorPulseConflictCenter conflictCenter,
        MirrorPulseSystemNotificationPublisher systemNotifications,
        AdapterInstanceProcessSupervisor workers,
        MirrorPulseNamespaceExecutionSession namespaceExecution,
        MirrorPulseNamespaceActor namespaceActor,
        MirrorPulseNamespaceWorkAdmission namespaceWork,
        MirrorPulseCloudHostSession session,
        MirrorPulseActiveRemotePoller remotePoller,
        MirrorPulseInstanceScheduler remoteScheduler,
        MirrorPulseAdapterTopology topology)
    {
        _paths = paths;
        _configurationStore = configurationStore;
        _configuration = configuration;
        _hostLease = hostLease;
        _catalog = catalog;
        _conflictCenter = conflictCenter;
        _systemNotifications = systemNotifications;
        _workers = workers;
        _namespaceExecution = namespaceExecution;
        _namespaceActor = namespaceActor;
        _namespaceWork = namespaceWork;
        _session = session;
        _remotePoller = remotePoller;
        _remoteScheduler = remoteScheduler;
        _topology = topology;
        _background = new(catalog);
        _conflictCommands = new(catalog, DispatchConflictAsync, _shutdown.Token);
    }

    public MirrorPulseStoragePaths Paths => _paths;

    public MirrorPulseLifecycleState State => _state;

    public bool IsRunning => _state is MirrorPulseLifecycleState.Running or MirrorPulseLifecycleState.Degraded;

    public bool ShutdownRequested => _shutdown.IsCancellationRequested;

    public MirrorPulseHostStatus GetHostStatus() => new(
        (_state == MirrorPulseLifecycleState.Running && (ReadBackgroundFailures() is not null ||
            _topology.Roots.Any(root => !_namespaceWork.IsAdmitted(root.RootId) &&
                (root.State == RootRegistrationState.Active || root.State == RootRegistrationState.Disabled &&
                    _session.NamespaceStartupResults.Any(result => result.RootId == root.RootId && result.RecoveryCode is not null))))
            ? MirrorPulseLifecycleState.Degraded : _state).ToString(),
        Environment.ProcessId,
        MirrorPulseControlPipeNames.CurrentUserV1(),
        _startedAt,
        IsRunning || _state == MirrorPulseLifecycleState.Starting,
        IsRunning || _state == MirrorPulseLifecycleState.Starting,
        _requestedAction,
        _startupPhase);

    public static async Task<MirrorPulseHostApplication> CreateAsync(
        MirrorPulseStoragePaths paths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var hostLease = MirrorPulseHostLease.CreateDefault();
        // A prior Host may have closed its control pipe while still releasing the
        // Cloud Files session. Give a CLI-initiated restart time to finish teardown.
        if (!hostLease.TryAcquire(TimeSpan.FromSeconds(5)))
        {
            hostLease.Dispose();
            throw new InvalidOperationException("Another MirrorPulse Host owns this current user's Host lease.");
        }

        MirrorPulseProductCatalog? catalog = null;
        MirrorPulseSystemNotificationPublisher? systemNotifications = null;
        AdapterInstanceProcessSupervisor? workers = null;
        MirrorPulseNamespaceExecutionSession? namespaceExecution = null;
        MirrorPulseNamespaceActor? namespaceActor = null;
        MirrorPulseNamespaceWorkAdmission? namespaceWork = null;
        MirrorPulseCloudHostSession? session = null;
        MirrorPulseActiveRemotePoller? remotePoller = null;
        var remoteScheduler = new MirrorPulseInstanceScheduler();
        try
        {
            var configurationStore = new MirrorPulseConfigurationStore(
                Path.Combine(paths.DataRootPath, "config.json"));
            MirrorPulseConfiguration configuration = await configurationStore.LoadAsync(cancellationToken)
                .ConfigureAwait(false) ?? new MirrorPulseConfiguration(
                    MirrorPulseConfiguration.CurrentSchemaVersion,
                    "en-US", false, false, [], ProductInfo.Name);
            catalog = await MirrorPulseProductCatalog.OpenAsync(paths, cancellationToken)
                .ConfigureAwait(false);
            await catalog.InterruptBackgroundCommandsAsync(cancellationToken).ConfigureAwait(false);
            await catalog.RecoverInstallationCleanupAsync(Path.Combine(paths.DataRootPath, "adapters", "installed"),
                cancellationToken: cancellationToken).ConfigureAwait(false);
            await catalog.InstallEditionAdaptersAsync(AppContext.BaseDirectory,
                Path.Combine(paths.DataRootPath, "adapters", "installed"), GetAdapterRuntimeIdentifier(), cancellationToken)
                .ConfigureAwait(false);
            MirrorPulseAdapterTopology topology = await catalog.ReadAdapterTopologyAsync(cancellationToken)
                .ConfigureAwait(false);
            var identityResolver = new MirrorPulseRemoteIdentityResolver(catalog);
            var rootRouter = new MirrorPulseRootRouter(paths.SyncRootPath, topology.Roots,
                await catalog.ReadManagedRootNamesAsync(cancellationToken).ConfigureAwait(false), identityResolver);
            var namespaceFence = new MirrorPulseRemoteNamespaceFence(rootRouter, catalog, allowOriginalMoveRecovery: true);
            var conflictCenter = new MirrorPulseConflictCenter();
            systemNotifications = new MirrorPulseSystemNotificationPublisher();
            var conflictNotifications = new MirrorPulseConflictNotificationBridge(
                async (record, token) =>
                {
                    if (!await catalog.IsConflictSnoozedAsync(record.ConflictId, token).ConfigureAwait(false))
                        await systemNotifications.PublishAsync(record, token).ConfigureAwait(false);
                });
            var credentialStore = new WindowsCredentialManagerStore();
            await new MirrorPulseAdapterInstanceProvisioner(catalog, credentialStore, paths.DataRootPath)
                .RecoverPendingCredentialsAsync(cancellationToken).ConfigureAwait(false);
            MirrorPulseCloudHostSession? currentSession = null;
            async ValueTask<MirrorPulseRemotePollApplyOutcome> ApplyCloudRemoteBatchAsync(
                InstanceId instanceId,
                CloudRemoteChangeBatch batch,
                CancellationToken batchCancellationToken)
                => await ApplyAdmittedCloudRemoteBatchAsync(instanceId, batch, null, batchCancellationToken).ConfigureAwait(false);

            async ValueTask<MirrorPulseRemotePollApplyOutcome> ApplyAdmittedCloudRemoteBatchAsync(
                InstanceId instanceId, CloudRemoteChangeBatch batch, MirrorPulseNamespaceWorkAdmission.WorkLease? admission,
                CancellationToken batchCancellationToken)
            {
                await namespaceFence.EnsureApplyAllowedAsync(instanceId, batch, batchCancellationToken).ConfigureAwait(false);
                var current = currentSession ?? throw new InvalidOperationException("The Cloud Files session has not started.");
                MirrorPulseRemoteBatchResult result = admission is null
                    ? await current.ApplyRemoteBatchAsync(instanceId, batch, catalog, conflictCenter, conflictNotifications,
                        cancellationToken: batchCancellationToken).ConfigureAwait(false)
                    : await current.ApplyAdmittedRemoteBatchAsync(instanceId, batch, catalog, conflictCenter, conflictNotifications,
                        admission, cancellationToken: batchCancellationToken).ConfigureAwait(false);
                if (result.RequiresRetry)
                {
                    await catalog.SaveInstanceRuntimeStateAsync(
                        new(instanceId, "Remote retry", false, null, "RemoteBatchRetry"),
                        batchCancellationToken).ConfigureAwait(false);
                }
                return MirrorPulseRemotePollApplyOutcome.FromResult(result);
            }

            async ValueTask ApplyRemoteBatchAsync(
                InstanceId instanceId,
                JsonElement payload,
                CancellationToken batchCancellationToken)
            {
                AdapterRemoteChangeBatch adapterBatch = payload.Deserialize<AdapterRemoteChangeBatch>()
                    ?? throw new InvalidDataException("The Adapter remote batch payload is empty.");
                await remoteScheduler.RunAsync(instanceId, async token =>
                {
                    // A streamed batch must not overtake the immutable polling intent.
                    if (await catalog.ReadPendingRemoteBatchAsync(instanceId, token).ConfigureAwait(false) is not null)
                        throw new InvalidOperationException("A remote polling batch must converge before streamed changes apply.");
                    MirrorPulseRemoteBatchResult result = await (currentSession ??
                        throw new InvalidOperationException("The Cloud Files session has not started."))
                        .ApplyAdapterRemoteBatchAsync(instanceId, adapterBatch, catalog, conflictCenter, conflictNotifications,
                            cancellationToken: token).ConfigureAwait(false);
                    if (result.RequiresRetry)
                        await catalog.SaveInstanceRuntimeStateAsync(new(instanceId, "Remote retry", false, null, "RemoteBatchRetry"), token).ConfigureAwait(false);
                    return MirrorPulseRemotePollApplyOutcome.FromResult(result);
                }, batchCancellationToken).ConfigureAwait(false);
            }

            workers = new AdapterInstanceProcessSupervisor(catalog, credentialStore, ApplyRemoteBatchAsync,
                Path.Combine(paths.DataRootPath, "logs", "workers"), instance => remotePoller?.NotifyWorkerConnected(instance));
            // Capture the normal Host user before local namespace work can impersonate its role.
            // All source RPC and lazy range bodies share this boundary, including polling and rescan.
            namespaceExecution = new MirrorPulseNamespaceExecutionSession();
            namespaceActor = new MirrorPulseNamespaceActor();
            namespaceWork = new MirrorPulseNamespaceWorkAdmission(rootRouter.Registrations.Select(root => root.RootId));
            var source = new MirrorPulseNormalUserWorkerTransport(namespaceExecution,
                workers, workers, workers, workers, workers);
            var directorySource = new MirrorPulseAdapterDirectoryPageSource(source);
            var provider = new MirrorPulseDemandProvider(rootRouter, source, directorySource, namespaceWork, catalog);
            session = MirrorPulseCloudHostSession.CreateDefault(
                paths, topology.Instances, topology.Roots, provider, source, source,
                rootRouter, catalog, instanceId => !workers.IsQuarantined(instanceId) && rootRouter.Registrations.Any(root =>
                    root.InstanceId == instanceId && root.State == RootRegistrationState.Active),
                conflictCenter, conflictNotifications, source, remoteScheduler, namespaceExecution, namespaceActor,
                namespaceWork, initializeNamespaceOnStart: true,
                transfers: new(source, source, source, source, workers.GetConnectedProtocolVersion, source));
            currentSession = session;
            var remoteSnapshotStore = new MirrorPulseFileRemotePollSnapshotStore(paths.DataRootPath);
            remotePoller = new MirrorPulseActiveRemotePoller(
                directorySource, topology.Instances, topology.Roots, ApplyCloudRemoteBatchAsync,
                snapshotStore: remoteSnapshotStore,
                pendingStore: new MirrorPulseCatalogRemotePollPendingStore(catalog), scheduler: remoteScheduler,
                mayPoll: namespaceFence.CanPollAsync, currentRoots: () => rootRouter.Registrations, namespaceWork: namespaceWork,
                mayReplay: namespaceFence.CanReplayAsync,
                diagnosticsDirectory: Path.Combine(paths.DataRootPath, "logs", "remote-poll"), identityResolver: identityResolver,
                applyAdmitted: ApplyAdmittedCloudRemoteBatchAsync, readPublishedCursor: session.ReadRemotePollCursorAsync,
                readMaterializedItems: session.ReadMaterializedRemoteItemsAsync, compareFileRevision: session.CompareFileRevisionAsync);

            var application = new MirrorPulseHostApplication(
                paths, configurationStore, configuration, hostLease, catalog, conflictCenter, systemNotifications,
                workers, namespaceExecution, namespaceActor, namespaceWork, session, remotePoller, remoteScheduler, topology);
            application.InitializeControlPlane(credentialStore);
            return application;
        }
        catch (Exception startupFailure)
        {
            await MirrorPulseHostResourceCleanup.RunAsync([
                () => remotePoller?.DisposeAsync() ?? ValueTask.CompletedTask,
                remoteScheduler.DisposeAsync,
                () => namespaceActor?.DisposeAsync() ?? ValueTask.CompletedTask,
                () => session?.DisposeAsync() ?? ValueTask.CompletedTask,
                () => namespaceWork?.DisposeAsync() ?? ValueTask.CompletedTask,
                () => workers?.DisposeAsync() ?? ValueTask.CompletedTask,
                () => namespaceExecution?.DisposeAsync() ?? ValueTask.CompletedTask,
                () => catalog?.DisposeAsync() ?? ValueTask.CompletedTask,
                () => { systemNotifications?.Dispose(); return ValueTask.CompletedTask; },
                () => { hostLease.Dispose(); return ValueTask.CompletedTask; }
            ], startupFailure).ConfigureAwait(false);
            throw;
        }
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        BeginStartup();
        return StartCoreAsync(cancellationToken);
    }

    /// <summary>Serves lifecycle control throughout initialization without admitting SDK-dependent requests early.</summary>
    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        BeginStartup();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        try { await MirrorPulseHostStartupLifetime.RunAsync(ServeAsync, StartCoreAsync, stop.Token).ConfigureAwait(false); }
        finally { _lifetimeDrained = true; }
    }

    private void BeginStartup()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_state != MirrorPulseLifecycleState.Created)
        {
            throw new InvalidOperationException("The MirrorPulse Host is already running.");
        }

        _hostLease.EnsureHeld();
        _state = MirrorPulseLifecycleState.Starting;
        _startedAt = DateTimeOffset.UtcNow;
        _requestedAction = null;
        _startupPhase = "CloudFiles";
    }

    private async Task StartCoreAsync(CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        try
        {
            await _session.StartAsync(stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            if (_state == MirrorPulseLifecycleState.Stopping) return;
            _startupPhase = "Adapters";
            await _workers.StartAsync(_topology).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            if (_state == MirrorPulseLifecycleState.Stopping) return;
            _startupPhase = "RemotePolling";
            await _remotePoller.StartAsync(stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            if (_state == MirrorPulseLifecycleState.Stopping) return;
            _conflictCommands.Start();
            _reminderLoop = RunRemindersAsync(_shutdown.Token);
            _network = new MirrorPulseNetworkMonitor(() =>
            {
                foreach (var root in _topology.Roots)
                {
                    if (root.State != RootRegistrationState.Active || !_workers.IsConnected(root.InstanceId) ||
                        _workers.IsQuarantined(root.InstanceId) || !_namespaceWork.IsAdmitted(root.RootId)) continue;
                    _remotePoller.NotifyNetworkRestored(root);
                    _session.NotifyNetworkRestored(root.InstanceId);
                }
            });
            _startupPhase = null;
            _state = MirrorPulseLifecycleState.Running;
            _startupReady.TrySetResult();
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { _state = MirrorPulseLifecycleState.Stopping; throw; }
        catch
        {
            _state = MirrorPulseLifecycleState.Failed;
            throw;
        }
    }

    public async Task ServeAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsRunning && _state != MirrorPulseLifecycleState.Starting)
        {
            throw new InvalidOperationException("The MirrorPulse Host must be running before serving control pipes.");
        }

        if (_serveTask is not null)
        {
            throw new InvalidOperationException("The MirrorPulse Host control pipes are already serving.");
        }

        if (_statusPipe is null || _controlPipe is null)
        {
            throw new InvalidOperationException("The MirrorPulse Host control plane is not initialized.");
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        _serveTask = Task.WhenAll(ServeOwnedAsync(ServeLegacyAsync), ServeOwnedAsync(_controlPipe.ServeAsync));
        await _serveTask.ConfigureAwait(false);

        async Task ServeLegacyAsync(CancellationToken token)
        {
            await _startupReady.Task.WaitAsync(token).ConfigureAwait(false);
            await _statusPipe.ServeAsync(token).ConfigureAwait(false);
        }

        async Task ServeOwnedAsync(Func<CancellationToken, Task> serve)
        {
            try { await serve(linked.Token).ConfigureAwait(false); }
            catch { await linked.CancelAsync().ConfigureAwait(false); throw; }
        }
    }

    public async Task<MirrorPulseAppStatusResponse> ReadStatusAsync(
        CancellationToken cancellationToken = default)
    {
        MirrorPulseAdapterTopology current = await _catalog.ReadAdapterTopologyAsync(cancellationToken)
            .ConfigureAwait(false);
        MirrorPulseCloudStatusSnapshot cloud = await _session.ReadStatusAsync(
            current.Instances.Select(instance => instance.InstanceId), cancellationToken)
            .ConfigureAwait(false);
        var entries = new List<MirrorPulseAppInstanceStatus>(current.Instances.Count);
        var installations = current.Installations.ToDictionary(installation => installation.InstallId);
        foreach (var instance in current.Instances)
        {
            MirrorPulseInstanceRuntimeState? runtime = await _catalog.ReadInstanceRuntimeStateAsync(
                instance.InstanceId, cancellationToken).ConfigureAwait(false);
            MirrorPulseInstanceCursorStatus? cursor = cloud.Cursors.SingleOrDefault(item =>
                item.InstanceId == instance.InstanceId);
            var installation = installations[instance.InstallId];
            var health = ReadAdapterHealth(installation, instance);
            var connection = _workers.ReadConnection(instance.InstanceId);
            string? phase = _workers.IsQuarantined(instance.InstanceId) ? "Quarantined" : runtime?.Phase;
            entries.Add(new MirrorPulseAppInstanceStatus(instance.InstanceId.ToString(),
                instance.DisplayName, instance.Enabled,
                instance.Enabled ? phase ?? "Not running" : "Offline",
                cursor?.CursorFingerprint, cursor?.UpdatedAt, runtime?.LastSuccessfulSync,
                runtime?.LastErrorCode, runtime?.TransferProgress)
            {
                WorkerConnected = instance.Enabled && connection is not null,
                Deployment = MirrorPulseDeploymentRuntime.Observe(instance, installation.Version, connection, phase,
                    health?.Any(issue => issue.RequiresConfiguration) == true),
                HealthIssues = health,
                RemotePolling = current.Roots.Where(root => root.InstanceId == instance.InstanceId)
                    .Select(_remotePoller.ReadRootStatus).ToArray(),
            });
        }

        var (uploadConflictCount, notifications) = await _catalog.ReadConflictPreviewAsync(
            cloud.LivePreviewConflictIds, cancellationToken).ConfigureAwait(false);
        var blocked = await _catalog.ReadBlockedPageAsync(50, null, cancellationToken).ConfigureAwait(false);
        return new MirrorPulseAppStatusResponse(cloud.PendingUploadCount,
            cloud.PendingRemoteConflictCount, entries, notifications,
            PendingUploadConflicts: uploadConflictCount,
            BlockedLocalOperations: blocked.Items)
        {
            BlockedOperationCount = blocked.Total,
            BlockedOperationCursor = blocked.NextCursor,
            BackgroundFailures = ReadBackgroundFailures(),
        };
    }

    private List<string>? ReadBackgroundFailures()
    {
        var failures = new List<string>();
        if (_session.JournalHealth is { Healthy: false } health) failures.Add(health.LastErrorCode ?? "JournalFailed");
        if (_conflictCommands.HasFailures) failures.Add("ConflictRecoveryFailed");
        if (_workers.HasFailures) failures.Add("WorkerFailed");
        if (_remotePoller.HasFailures) failures.Add("RemotePollingFailed");
        if (_network?.HasFailures is true) failures.Add("NetworkRecoveryFailed");
        return failures.Count == 0 ? null : failures;
    }

    public async Task<MirrorPulseControlTopology> ReadTopologyAsync(
        CancellationToken cancellationToken = default)
    {
        MirrorPulseAdapterTopology topology = await _catalog.ReadAdapterTopologyAsync(cancellationToken)
            .ConfigureAwait(false);
        IReadOnlyList<MirrorPulseInstanceRuntimeState> runtime =
            await MirrorPulseProductCatalog.ReadRuntimeSnapshotAsync(_paths, cancellationToken)
                .ConfigureAwait(false);
        IReadOnlyList<RootId> deferredRescans = await _catalog.ReadDeferredRescanRootsAsync(cancellationToken).ConfigureAwait(false);
        var installations = topology.Installations.ToDictionary(installation => installation.InstallId);
        var runtimeByInstance = runtime.ToDictionary(state => state.InstanceId);
        return new MirrorPulseControlTopology(
            topology.Installations.Select(installation => new MirrorPulseControlInstallation(
                installation.AdapterId.ToString(),
                installation.InstallId.ToString(),
                installation.Version,
                installation.Publisher,
                installation.InstallationDirectory,
                installation.PackageSha256.ToString(),
                installation.Source.ToString(),
                installation.SourceReference,
                installation.IsSigned,
                installation.InstalledAt,
                installation.LifecycleState.ToString(),
                installation.Manifest.MinimumMirrorPulseVersion)
            {
                Form = new(installation.Manifest.LocaleMetadata.TryGetValue("en-US", out AdapterLocaleMetadata? locale)
                        ? locale.DisplayName : installation.AdapterId.ToString(),
                    installation.Manifest.RootDefinitions.Select(root => new MirrorPulseControlAdapterRootDefinition(
                        root.Key, root.Label, root.DirectoryName)).ToArray(),
                    installation.Manifest.ConfigurationFields)
                {
                    Presentation = installation.Manifest.Presentation?.Resolve(_configuration.Locale),
                    LogoPath = installation.Manifest.Presentation?.LogoPath,
                },
            }).ToArray(),
            topology.Instances.Select(instance =>
            {
                var installation = installations[instance.InstallId];
                var health = ReadAdapterHealth(installation, instance);
                return new MirrorPulseControlInstance(instance.AdapterId.ToString(), instance.InstallId.ToString(),
                    instance.InstanceId.ToString(), instance.DisplayName, instance.Configuration, instance.CredentialReferences,
                    instance.FileCacheDirectory, instance.TransferCacheDirectory, instance.Enabled, instance.LifecycleState.ToString(),
                    instance.WorkerSessionId?.ToString(), instance.CreatedAt)
                {
                    Deployment = MirrorPulseDeploymentRuntime.Observe(instance, installation.Version,
                        _workers.ReadConnection(instance.InstanceId), _workers.IsQuarantined(instance.InstanceId) ? "Quarantined" : runtimeByInstance.GetValueOrDefault(instance.InstanceId)?.Phase,
                        health?.Any(issue => issue.RequiresConfiguration) == true),
                    ConfigurationRevision = installation.Manifest.Presentation is not null
                        ? instance.ConfigurationRevision ?? Guid.Empty : null,
                    ConfiguredPasswordFields = installation.Manifest.Presentation is not null
                        ? instance.CredentialBindings?.Keys.Order(StringComparer.Ordinal).ToArray() ?? [] : null,
                    HealthIssues = health,
                };
            }).ToArray(),
            topology.Roots.Where(root => !root.IsRetired).Select(root => new MirrorPulseControlRoot(
                root.AdapterId.ToString(),
                root.InstanceId.ToString(),
                root.RootId.ToString(),
                root.UniquenessKey,
                root.Label,
                root.DirectoryName,
                root.CustomEntry,
                root.State.ToString(),
                root.RegisteredAt)).ToArray(),
            runtime.Select(state => new MirrorPulseControlRuntimeState(
                state.InstanceId.ToString(),
                state.Phase,
                state.RequiresFullRescan || topology.Roots.Any(root => root.InstanceId == state.InstanceId && deferredRescans.Contains(root.RootId)),
                state.LastSuccessfulSync,
                state.LastErrorCode,
                state.TransferProgress?.Operation,
                state.TransferProgress?.BytesTransferred,
                state.TransferProgress?.TotalBytes,
                state.TransferProgress?.UpdatedAt)).ToArray());
    }

    private IReadOnlyList<MirrorPulseAdapterHealthIssue>? ReadAdapterHealth(InstalledAdapter installation, AdapterInstance instance)
    {
        IReadOnlyList<MirrorPulseAdapterHealthIssue> issues = AdapterDeploymentHealth.Read(installation, instance,
            _workers.ReadReportedHealth(instance), _configuration.Locale);
        return issues.Count == 0 ? null : issues;
    }

    public async Task<MirrorPulseControlSettings> ReadSettingsAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ToControlSettings(_configuration, await EditionStartup.ReadAsync().ConfigureAwait(false));
    }

    public async Task<IReadOnlyList<MirrorPulseControlRootStatus>> ReadRootsAsync(CancellationToken cancellationToken = default)
    {
        MirrorPulseControlTopology topology = await ReadTopologyAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<MirrorPulseRootRenameIntent> renames = await _catalog.ReadManagedRootRenamesAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<RootId> deferred = await _catalog.ReadDeferredRescanRootsAsync(cancellationToken).ConfigureAwait(false);
        return topology.Roots.Select(root =>
        {
            RootId id = RootId.Parse(root.RootId);
            MirrorPulseRootRenameIntent? pending = renames.SingleOrDefault(intent => intent.RootId == id && intent.IsPending);
            var rename = pending is null ? null : new MirrorPulseControlRootRename(pending.OperationId.ToString("D"),
                pending.SourceName, pending.TargetName, pending.Phase.ToString(), pending.UpdatedAt);
            bool ready = _namespaceWork.IsAdmitted(id);
            var startup = _session.NamespaceStartupResults.SingleOrDefault(result => result.RootId == id);
            return new MirrorPulseControlRootStatus(root, pending is null && (ready || root.State == nameof(RootRegistrationState.Disabled)) ? root.State : "NamespaceRecovery",
                deferred.Contains(id) || pending is not null, rename, ready,
                ready || root.State == nameof(RootRegistrationState.Disabled) && startup?.RecoveryCode is null ? null : startup?.OperationId,
                ready ? null : startup?.RecoveryCode);
        }).ToArray();
    }

    private void InitializeControlPlane(ISecureCredentialStore credentialStore)
    {
        var provisioner = new MirrorPulseAdapterInstanceProvisioner(
            _catalog, credentialStore, _paths.DataRootPath, _workers);
        var authorization = new AdapterAuthorizationCoordinator(_catalog, credentialStore, provisioner, _paths.DataRootPath);
        _adapterAuthorization = authorization;
        _statusPipe = new MirrorPulseAppStatusPipe(
            ReadStatusAsync,
            SnoozeConflictAsync,
            SetInstanceEnabledAsync,
            SelectInstallationAsync,
            InstallAdapterAsync,
            (request, cancellationToken) => CreateInstanceAsync(authorization, request, cancellationToken),
            ResolveConflictAsync);
        var dispatcher = new MirrorPulseControlDispatcher();
        dispatcher.Register<BlockedPageArguments, ControlBlockedPage>(
            MirrorPulseControlCommands.SyncBlocked, async (request, token) =>
            {
                var page = await _catalog.ReadBlockedPageAsync(request.Limit, request.Cursor, token).ConfigureAwait(false);
                return new ControlBlockedPage(page.Items.Select(row => new BlockedOperationItem(
                    row.OperationId, row.RelativePath, row.Reason.ToString())).ToArray(), page.Total, page.NextCursor);
            });
        dispatcher.Register<OperationStartArguments, MirrorPulseControlOperation>(
            MirrorPulseControlCommands.OperationStart, (request, token) => new(StartBackgroundAsync(request, token)));
        new MirrorPulseLegacyCommandBridge(
            ReadStatusAsync,
            SnoozeConflictAsync,
            null,
            SetInstanceEnabledAsync,
            SelectInstallationAsync,
            InstallAdapterAsync,
            (request, cancellationToken) => CreateInstanceAsync(authorization, request, cancellationToken),
            _ => Task.FromResult(GetHostStatus()),
            StartRequestedAsync,
            StopRequestedAsync,
            RestartRequestedAsync,
            ReadTopologyAsync,
            ReadSettingsAsync,
            UpdateSettingsAsync,
            (request, token) => CollectDiagnosticsAsync(request, null, token),
            (request, token) => RefreshAsync(request, false, token),
            (instanceId, arguments, cancellationToken) => ConfigureInstanceAsync(authorization, instanceId,
                arguments, cancellationToken),
            ReadConflictsAsync,
            GetOperationAsync,
            WatchOperationAsync,
            CancelOperationAsync,
            RemoveAdapterAsync,
            ExecuteNamespaceMemberMoveAsync,
            ExecuteNamespaceBirthRecoveryAsync)
            .Register(dispatcher);
        dispatcher.Register<ConflictResolveArguments, MirrorPulseAppStatusResponse>(MirrorPulseControlCommands.ConflictResolve,
            (arguments, token) => new(SubmitConflictAsync(arguments, token)));
        MirrorPulseAdapterAuthorizationCommands.Register(dispatcher, authorization);
        dispatcher.Register<InstanceRemoveArguments, MirrorPulseAppStatusResponse>(MirrorPulseControlCommands.InstanceRemove,
            async (arguments, token) =>
            {
                if (arguments.Confirmed == arguments.Preview) throw new ArgumentException("Choose preview or confirmed removal.");
                var id = InstanceId.Parse(arguments.InstanceId);
                var install = InstallId.Parse(arguments.InstallId);
                await _deploymentChanges.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    await _session.RemoveDeploymentAsync(id, async current =>
                    {
                        if (arguments.Preview)
                            await _catalog.PreviewDeploymentRemovalAsync(id, install, arguments.Revision, current).ConfigureAwait(false);
                        else
                            _topology = await provisioner.RemoveAsync(id, install, arguments.Revision, current).ConfigureAwait(false);
                    }, token).ConfigureAwait(false);
                }
                finally { _deploymentChanges.Release(); }
                return await ReadStatusAsync(token).ConfigureAwait(false);
            });
        dispatcher.Register<InstanceIdArguments, MirrorPulseAppStatusResponse>(MirrorPulseControlCommands.InstanceRetry,
            async (arguments, token) =>
            {
                await _deploymentChanges.WaitAsync(token).ConfigureAwait(false);
                try { await _workers.StartInstanceAsync(InstanceId.Parse(arguments.InstanceId), retry: true, token).ConfigureAwait(false); }
                finally { _deploymentChanges.Release(); }
                return await ReadStatusAsync(token).ConfigureAwait(false);
            });
        var updates = new AdapterUpdateCoordinator(_catalog, _workers, _paths.DataRootPath, GetAdapterRuntimeIdentifier());
        dispatcher.Register<InstanceIdArguments, AdapterUpdateCheck>(MirrorPulseControlCommands.InstanceCheckUpdate,
            (arguments, token) => new(updates.CheckAsync(InstanceId.Parse(arguments.InstanceId), token)));
        dispatcher.Register<InstanceInstallUpdateArguments, AdapterUpdateInstallation>(MirrorPulseControlCommands.InstanceInstallUpdate,
            (arguments, token) => new(updates.InstallAsync(arguments.OfferId, token)));
        dispatcher.Register<ControlEmptyArguments, IReadOnlyList<MirrorPulseControlRootStatus>>(
            MirrorPulseControlCommands.RootList, async (_, token) => await ReadRootsAsync(token).ConfigureAwait(false));
        dispatcher.Register<ConflictRefreshVersionArguments, MirrorPulseControlConflictVersionRefresh>(
            MirrorPulseControlCommands.ConflictRefreshVersion, async (arguments, token) =>
                await RefreshConflictVersionAsync(arguments, token).ConfigureAwait(false));
        dispatcher.Register<RootRecoverArguments, MirrorPulseControlRootRecovery>(
            MirrorPulseControlCommands.RootRecover, RecoverRootRenameAsync);
        dispatcher.Register<RootPrepareRenameArguments, MirrorPulseControlRootRenamePreparation>(
            MirrorPulseControlCommands.RootPrepareRename, PrepareRootRenameAsync);
        dispatcher.Register<RootExecuteRenameArguments, MirrorPulseControlRootExecution>(
            MirrorPulseControlCommands.RootExecuteRename, ExecuteRootRenameAsync);
        dispatcher.Register<RootCancelRenameArguments, MirrorPulseControlRootCancellation>(
            MirrorPulseControlCommands.RootCancelRename, CancelRootRenameAsync);
        dispatcher.Register<DiagnosticsPreviewArguments, DiagnosticsPreview>(
            MirrorPulseControlCommands.DiagnosticsPreview, (request, _) =>
            {
                if (request.OperationId == Guid.Empty) throw new ArgumentException("An operation ID is required.");
                return ValueTask.FromResult(new DiagnosticsPreview(request.OperationId,
                    _catalog.DiagnosticDestination(request.OperationId), request.IncludeLogs,
                    "Local ZIP only. Host state, process ID, installation and deployment counts." +
                    (request.IncludeLogs ? " Includes filtered diagnostic logs if available." : " No logs.")));
            });
        dispatcher.Register<NamespaceMemberInspectArguments, MirrorPulseControlNamespaceMemberInspection>(
            MirrorPulseControlCommands.NamespaceMemberInspect, InspectNamespaceMemberAsync);
        dispatcher.Register<NamespaceMemberTreeArguments, IReadOnlyList<MirrorPulseControlNamespaceMemberTreeEntry>>(
            MirrorPulseControlCommands.NamespaceMemberTree, ReadNamespaceMemberTreeAsync);
        dispatcher.Register<NamespaceMemberPrepareMoveArguments, MirrorPulseControlNamespaceMemberMovePreparation>(
            MirrorPulseControlCommands.NamespaceMemberPrepareMove, PrepareNamespaceMemberMoveAsync);
        dispatcher.Register<NamespaceMemberCreateArguments, MirrorPulseControlNamespaceMemberCreation>(
            MirrorPulseControlCommands.NamespaceMemberCreate, CreateNamespaceMemberAsync);
        dispatcher.Register<NamespaceMemberPrepareImportArguments, MirrorPulseControlNamespaceImportPreparation>(
            MirrorPulseControlCommands.NamespaceMemberPrepareImport, PrepareNamespaceImportAsync);
        dispatcher.Register<NamespaceMemberImportArguments, MirrorPulseControlNamespaceMemberCreation>(
            MirrorPulseControlCommands.NamespaceMemberImport, ExecuteNamespaceImportAsync);
        dispatcher.Register<NamespaceMemberImportStatusArguments, MirrorPulseControlNamespaceImportStatus>(
            MirrorPulseControlCommands.NamespaceMemberImportStatus, ReadNamespaceImportStatusAsync);
        dispatcher.Register<NamespaceMemberPrepareReplaceArguments, MirrorPulseControlNamespaceReplacementPreparation>(
            MirrorPulseControlCommands.NamespaceMemberPrepareReplace, PrepareNamespaceReplacementAsync);
        dispatcher.Register<NamespaceMemberReplaceArguments, MirrorPulseControlNamespaceReplacementCompletion>(
            MirrorPulseControlCommands.NamespaceMemberReplace, ExecuteNamespaceReplacementAsync);
        dispatcher.Register<NamespaceMemberReplacementStatusArguments, MirrorPulseControlNamespaceReplacementStatus>(
            MirrorPulseControlCommands.NamespaceMemberReplacementStatus, ReadNamespaceReplacementStatusAsync);
        dispatcher.Register<NamespaceProtectionCapturesArguments, IReadOnlyList<MirrorPulseControlPermissionCapture>>(
            MirrorPulseControlCommands.NamespaceProtectionCaptures, ReadNamespacePermissionCapturesAsync);
        dispatcher.Register<NamespaceProtectionRecoverTreeArguments, MirrorPulseControlOriginalTreeRecovery>(
            MirrorPulseControlCommands.NamespaceProtectionRecoverTree, RecoverNamespaceOriginalTreeAsync);
        dispatcher.Register<NamespaceProtectionInitializeArguments, MirrorPulseControlNamespaceInitialization>(
            MirrorPulseControlCommands.NamespaceProtectionInitialize, InitializeNamespaceProtectionAsync);
        dispatcher.Register<NamespaceProtectionRecoverCurrentArguments, MirrorPulseControlNamespaceInitialization>(
            MirrorPulseControlCommands.NamespaceProtectionRecoverCurrent, RecoverNamespaceCurrentTreeAsync);
        dispatcher.Register<NamespaceProtectionRecoverRootArguments, MirrorPulseControlNamespaceInitialization>(
            MirrorPulseControlCommands.NamespaceProtectionRecoverRoot, RecoverNamespaceRootAsync);
        dispatcher.Register<NamespaceProtectionInitializationStatusArguments, MirrorPulseControlNamespaceInitialization>(
            MirrorPulseControlCommands.NamespaceProtectionInitializationStatus, ReadNamespaceInitializationStatusAsync);
        dispatcher.Register<NamespaceProtectionInitializationsArguments, IReadOnlyList<MirrorPulseControlNamespaceInitialization>>(
            MirrorPulseControlCommands.NamespaceProtectionInitializations, ReadNamespaceInitializationsAsync);
        dispatcher.Register<NamespaceMemberPrepareRetirementArguments, MirrorPulseControlNamespaceMemberRetirementPreparation>(
            MirrorPulseControlCommands.NamespaceMemberPrepareRetirement, PrepareNamespaceMemberRetirementAsync);
        dispatcher.Register<NamespaceMemberRetirementArguments, MirrorPulseControlNamespaceMemberRetirementResult>(
            MirrorPulseControlCommands.NamespaceMemberRetirement, ExecuteNamespaceMemberRetirementAsync);
        dispatcher.Register<NamespaceMemberRetirementStatusArguments, MirrorPulseControlNamespaceMemberRetirementResult>(
            MirrorPulseControlCommands.NamespaceMemberRetirementStatus, ReadNamespaceMemberRetirementAsync);
        RegisterRemoteRetirementQueries(dispatcher);
        RegisterRemoteDeleteRecovery(dispatcher);
        RegisterRemoteUpdateRecovery(dispatcher);
        RegisterTransferQueries(dispatcher);
        dispatcher.Register<NamespaceMemberMoveStatusArguments, MirrorPulseControlNamespaceMemberMoveStatus>(
            MirrorPulseControlCommands.NamespaceMemberMoveStatus, ReadNamespaceMemberMoveStatusAsync);
        _controlPipe = new MirrorPulseControlPipeServer((request, token) =>
            MirrorPulseControlStartupAdmission.Reject(_state, request) is { } rejection
                ? ValueTask.FromResult(rejection) : dispatcher.DispatchAsync(request, token));
    }

    private async ValueTask<MirrorPulseControlRootRecovery> RecoverRootRenameAsync(RootRecoverArguments arguments,
        CancellationToken cancellationToken)
    {
        MirrorPulseManagedRootRenameRecovery recovery = await _session.RecoverManagedRootRenameAsync(
            arguments.OperationId, cancellationToken).ConfigureAwait(false);
        CloudDirectoryMoveReconciliationResult? receipt = recovery.LibraryResult;
        return new(recovery.Intent.OperationId, recovery.Intent.RootId.ToString(), recovery.Intent.Phase.ToString(),
            receipt?.NativeMoveObserved, receipt?.DurableProjectionCommitted, receipt?.RequiresFullRescan,
            receipt?.Outcome.ToString(), receipt?.Stage.ToString(), receipt?.NativeHResult);
    }

    private async ValueTask<MirrorPulseControlRootRenamePreparation> PrepareRootRenameAsync(
        RootPrepareRenameArguments arguments, CancellationToken cancellationToken)
    {
        if (arguments.RootId == Guid.Empty) throw new ArgumentException("A root ID is required.", nameof(arguments));
        ArgumentException.ThrowIfNullOrWhiteSpace(arguments.Label);
        var history = await MirrorPulseRootLabelFailureDiagnostics.RunPreparationAsync(arguments.RootId,
            () => _session.PrepareManagedRootRenameAsync(RootId.Parse(arguments.RootId.ToString("D")), arguments.Label, cancellationToken),
            async entry =>
            {
                using var log = new LocalRollingLogWriter(Path.Combine(_paths.DataRootPath, "logs", "root-labels"));
                await log.WriteAsync(entry, CancellationToken.None).ConfigureAwait(false);
            }).ConfigureAwait(false);
        return new(history.Intent.OperationId.ToString("D"), history.Intent.RootId.ToString(), history.Intent.SourceName,
            history.Intent.TargetName, history.Intent.Phase.ToString(), history.Intent.UpdatedAt);
    }

    private async ValueTask<MirrorPulseControlRootExecution> ExecuteRootRenameAsync(RootExecuteRenameArguments arguments,
        CancellationToken cancellationToken)
    {
        if (arguments.OperationId == Guid.Empty) throw new ArgumentException("The original Label operation is required.", nameof(arguments));
        var result = await MirrorPulseRootLabelExecutionFailureDiagnostics.RunWithProgressAsync(arguments.OperationId,
            () => _session.ExecuteManagedRootRenameAsync(arguments.OperationId, cancellationToken),
            async entry =>
            {
                using var log = new LocalRollingLogWriter(Path.Combine(_paths.DataRootPath, "logs", "root-labels"));
                await log.WriteAsync(entry, CancellationToken.None).ConfigureAwait(false);
            }).ConfigureAwait(false);
        return new(result.Intent.OperationId, result.Intent.RootId.ToString(), result.Intent.Phase.ToString(),
            result.Intent.SourceName, result.Intent.TargetName, result.CurrentDirectoryName, result.MemberCount,
            result.CurrentTreeAudited, result.NamespaceReady);
    }

    private async ValueTask<MirrorPulseControlRootCancellation> CancelRootRenameAsync(RootCancelRenameArguments arguments,
        CancellationToken cancellationToken)
    {
        if (arguments.OperationId == Guid.Empty) throw new ArgumentException("The original Label operation is required.", nameof(arguments));
        var result = await MirrorPulseRootLabelCancellationFailureDiagnostics.RunWithProgressAsync(arguments.OperationId,
            () => _session.CancelManagedRootRenameAsync(arguments.OperationId, cancellationToken),
            async entry =>
            {
                using var log = new LocalRollingLogWriter(Path.Combine(_paths.DataRootPath, "logs", "root-labels"));
                await log.WriteAsync(entry, CancellationToken.None).ConfigureAwait(false);
            }).ConfigureAwait(false);
        return new(result.Intent.OperationId, result.Intent.RootId.ToString(), result.Intent.Phase.ToString(),
            result.Intent.SourceName, result.Intent.TargetName, result.CancelledAt, result.CurrentDirectoryName,
            result.MemberCount, result.CurrentTreeAudited, result.NamespaceReady);
    }

    private async ValueTask<MirrorPulseControlNamespaceMemberCreation> CreateNamespaceMemberAsync(
        NamespaceMemberCreateArguments arguments, CancellationToken cancellationToken)
    {
        if (arguments.OperationId == Guid.Empty || arguments.ParentMemberId == Guid.Empty)
            throw new ArgumentException("Operation and parent member IDs are required.", nameof(arguments));
        ArgumentException.ThrowIfNullOrWhiteSpace(arguments.Name);
        var member = await _session.CreateNamespaceMemberAsync(arguments.OperationId, arguments.ParentMemberId,
            arguments.Name, arguments.IsDirectory, cancellationToken).ConfigureAwait(false);
        return new(arguments.OperationId, member.MemberId, member.ParentMemberId!.Value, member.RelativePath, member.IsDirectory, true);
    }

    private async ValueTask<MirrorPulseControlNamespaceImportPreparation> PrepareNamespaceImportAsync(
        NamespaceMemberPrepareImportArguments arguments, CancellationToken cancellationToken)
    {
        var plan = await _session.PrepareNamespaceImportAsync(arguments.OperationId, arguments.ParentMemberId,
            arguments.Name, arguments.SourcePath, cancellationToken).ConfigureAwait(false);
        var content = plan.Content ?? throw new InvalidDataException("The prepared import has no content intent.");
        return new(plan.OperationId, arguments.ParentMemberId, arguments.Name, content.Length, content.Sha256, plan.PreparedAt);
    }

    private async ValueTask<MirrorPulseControlNamespaceMemberCreation> ExecuteNamespaceImportAsync(
        NamespaceMemberImportArguments arguments, CancellationToken cancellationToken)
    {
        var member = await _session.ExecuteNamespaceImportAsync(arguments.OperationId, cancellationToken).ConfigureAwait(false);
        return new(arguments.OperationId, member.MemberId, member.ParentMemberId!.Value, member.RelativePath, member.IsDirectory, true);
    }

    private async ValueTask<MirrorPulseControlNamespaceImportStatus> ReadNamespaceImportStatusAsync(
        NamespaceMemberImportStatusArguments arguments, CancellationToken cancellationToken)
    {
        var status = await _session.ReadNamespaceImportStatusAsync(arguments.OperationId, cancellationToken).ConfigureAwait(false);
        return new(status.OperationId, status.RelativePath, status.Phase, status.Length, status.Sha256, status.Started,
            status.OriginalBindingRecorded, status.ContentRecorded, status.Converted, status.Protected, status.Registered, status.RequiresRecovery);
    }

    private async ValueTask<MirrorPulseControlNamespaceReplacementPreparation> PrepareNamespaceReplacementAsync(
        NamespaceMemberPrepareReplaceArguments arguments, CancellationToken cancellationToken)
    {
        var prepared = await _session.PrepareNamespaceReplacementAsync(arguments.OperationId, arguments.MemberId, arguments.SourcePath, cancellationToken).ConfigureAwait(false);
        return new(arguments.OperationId, prepared.Intent.MemberId, prepared.Intent.Original.Context.Location.RelativePath,
            prepared.Intent.Content.Length, prepared.Intent.Content.Sha256, prepared.Intent.PreparedAt);
    }

    private async ValueTask<IReadOnlyList<MirrorPulseControlPermissionCapture>> ReadNamespacePermissionCapturesAsync(
        NamespaceProtectionCapturesArguments arguments, CancellationToken cancellationToken)
    {
        var captures = await _session.ReadNamespacePermissionTreesAsync(new(arguments.RootId), arguments.AfterManifestId,
            arguments.Limit, cancellationToken).ConfigureAwait(false);
        return captures.Select(tree => new MirrorPulseControlPermissionCapture(tree.Definition.ManifestId,
            tree.Definition.Anchor.Intent.RootId!.Value.Value, tree.Phase.ToString(), tree.CapturedMembers,
            tree.Definition.ExpectedMembers, tree.Definition.CreatedAt, tree.Seal?.SealedAt)).ToArray();
    }

    private async ValueTask<MirrorPulseControlOriginalTreeRecovery> RecoverNamespaceOriginalTreeAsync(
        NamespaceProtectionRecoverTreeArguments arguments, CancellationToken cancellationToken)
    {
        var restored = await _session.RecoverNamespaceOriginalTreeAsync(arguments.ManifestId, cancellationToken).ConfigureAwait(false);
        return new(restored.ManifestId, restored.Outcome.ToString(), restored.CompletedMembers, restored.ObservedAt,
            restored.RecoveryReason?.ToString());
    }

    private async ValueTask<MirrorPulseControlNamespaceInitialization> InitializeNamespaceProtectionAsync(
        NamespaceProtectionInitializeArguments arguments, CancellationToken cancellationToken)
    {
        try { _ = await _session.InitializeNamespaceProtectionAsync(arguments.OperationId, cancellationToken).ConfigureAwait(false); }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            // Admission may already own a durable fence. Return its operation ID even when the
            // CLI generated it, so a recoverable native boundary never hides the retry handle.
            if (await _catalog.ReadNamespaceInitializationAsync(arguments.OperationId, CancellationToken.None).ConfigureAwait(false) is null) throw;
            var pending = await ReadNamespaceInitializationStatusAsync(new(arguments.OperationId), CancellationToken.None).ConfigureAwait(false);
            if (pending.InventoryKind is not null && pending.InventoryKind != nameof(MirrorPulseNamespaceInitializationInventoryKind.OriginalInventory))
                throw new ArgumentException("The operation ID completed a different namespace inventory.", nameof(arguments));
            return pending with { RecoveryCode = pending.Phase == "Pending" ? "OriginalInventoryRecoveryRequired" : null };
        }
        return await ReadNamespaceInitializationStatusAsync(new(arguments.OperationId), cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<MirrorPulseControlNamespaceInitialization> ReadNamespaceInitializationStatusAsync(
        NamespaceProtectionInitializationStatusArguments arguments, CancellationToken cancellationToken)
    {
        var status = await _session.ReadNamespaceInitializationStatusAsync(arguments.OperationId, cancellationToken).ConfigureAwait(false);
        return ToControlInitialization(status);
    }

    private async ValueTask<MirrorPulseControlNamespaceInitialization> RecoverNamespaceCurrentTreeAsync(
        NamespaceProtectionRecoverCurrentArguments arguments, CancellationToken cancellationToken)
    {
        try { _ = await _session.RecoverNamespaceCurrentTreeAsync(arguments.OperationId, cancellationToken).ConfigureAwait(false); }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            if (await _catalog.ReadNamespaceInitializationAsync(arguments.OperationId, CancellationToken.None).ConfigureAwait(false) is null) throw;
            var pending = await ReadNamespaceInitializationStatusAsync(new(arguments.OperationId), CancellationToken.None).ConfigureAwait(false);
            if (pending.ScopeRootId is not null || pending.InventoryKind is not null && pending.InventoryKind != nameof(MirrorPulseNamespaceInitializationInventoryKind.CurrentInventory))
                throw new ArgumentException("The operation ID completed a different namespace inventory.", nameof(arguments));
            return pending with { RecoveryCode = pending.Phase == "Pending" ? "CurrentInventoryRecoveryRequired" : null };
        }
        return await ReadNamespaceInitializationStatusAsync(new(arguments.OperationId), cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<MirrorPulseControlNamespaceInitialization> RecoverNamespaceRootAsync(
        NamespaceProtectionRecoverRootArguments arguments, CancellationToken cancellationToken)
    {
        if (arguments.OperationId == Guid.Empty || arguments.RootId == Guid.Empty)
            throw new ArgumentException("Selected-root recovery requires nonempty operation and root IDs.", nameof(arguments));
        try { _ = await _session.RecoverNamespaceRootAsync(arguments.OperationId, new RootId(arguments.RootId), cancellationToken).ConfigureAwait(false); }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            if (await _catalog.ReadNamespaceInitializationAsync(arguments.OperationId, CancellationToken.None).ConfigureAwait(false) is null) throw;
            var pending = await ReadNamespaceInitializationStatusAsync(new(arguments.OperationId), CancellationToken.None).ConfigureAwait(false);
            if (pending.ScopeRootId != arguments.RootId || pending.InventoryKind != nameof(MirrorPulseNamespaceInitializationInventoryKind.CurrentInventory))
                throw new ArgumentException("The operation ID belongs to a different namespace inventory or root.", nameof(arguments));
            return pending with { RecoveryCode = pending.Phase == "Pending" ? "RootInventoryRecoveryRequired" : null };
        }
        return await ReadNamespaceInitializationStatusAsync(new(arguments.OperationId), cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<IReadOnlyList<MirrorPulseControlNamespaceInitialization>> ReadNamespaceInitializationsAsync(
        NamespaceProtectionInitializationsArguments arguments, CancellationToken cancellationToken)
    {
        var attempts = await _catalog.ReadNamespaceInitializationsAsync(arguments.AfterOperationId, arguments.Limit, cancellationToken).ConfigureAwait(false);
        return attempts.Select(ToControlInitialization).ToArray();
    }

    private static MirrorPulseControlNamespaceInitialization ToControlInitialization(MirrorPulseNamespaceInitializationStatus status) =>
        new(status.Intent.OperationId, status.Completion is null ? "Pending" : "Completed",
            status.Intent.Roots.Select(root => root.RootId.Value).ToArray(), status.Completion?.MemberCount,
            status.Intent.PreparedAt, status.Completion?.CompletedAt,
            InventoryKind: (status.Completion?.InventoryKind ?? status.Intent.RequestedInventoryKind)?.ToString(),
            ScopeRootId: status.Intent.Version == 4 ? status.Intent.Roots[0].RootId.Value : null);

    private async ValueTask<MirrorPulseControlNamespaceReplacementCompletion> ExecuteNamespaceReplacementAsync(
        NamespaceMemberReplaceArguments arguments, CancellationToken cancellationToken)
    {
        var completed = await _session.ExecuteNamespaceReplacementAsync(arguments.OperationId, cancellationToken).ConfigureAwait(false);
        var status = await _session.ReadNamespaceReplacementStatusAsync(arguments.OperationId, cancellationToken).ConfigureAwait(false);
        return new(completed.OperationId, completed.MemberId, status.RelativePath, completed.CompletedAt, true);
    }

    private async ValueTask<MirrorPulseControlNamespaceReplacementStatus> ReadNamespaceReplacementStatusAsync(
        NamespaceMemberReplacementStatusArguments arguments, CancellationToken cancellationToken)
    {
        var status = await _session.ReadNamespaceReplacementStatusAsync(arguments.OperationId, cancellationToken).ConfigureAwait(false);
        return new(status.OperationId, status.MemberId, status.RelativePath, status.Phase, status.Length, status.Sha256, status.Started,
            status.ActionRecorded, status.BackupRecorded, status.WriteStarted, status.ContentRecorded, status.ProtectionRestored,
            status.Completed, status.Cancelled, status.RequiresRecovery);
    }

    private async ValueTask<MirrorPulseControlNamespaceMemberInspection> InspectNamespaceMemberAsync(
        NamespaceMemberInspectArguments arguments, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments.RelativePath);
        var member = await _session.InspectNamespaceMemberAsync(arguments.RelativePath, arguments.IsDirectory, cancellationToken).ConfigureAwait(false);
        return new(member.MemberId, member.ActualParentMemberId, member.RootId?.ToString(), member.RelativePath,
            member.IsDirectory, member.NativeItemId, member.ObservedAt, member.ContentAvailability, member.PinState);
    }

    private async ValueTask<IReadOnlyList<MirrorPulseControlNamespaceMemberTreeEntry>> ReadNamespaceMemberTreeAsync(
        NamespaceMemberTreeArguments arguments, CancellationToken cancellationToken)
    {
        if (arguments.MemberId == Guid.Empty) throw new ArgumentException("A member ID is required.", nameof(arguments));
        var tree = await _session.ReadNamespaceMemberTreeAsync(arguments.MemberId, cancellationToken).ConfigureAwait(false);
        return tree.Select(entry => new MirrorPulseControlNamespaceMemberTreeEntry(entry.MemberId,
            entry.ParentMemberId, entry.RelativePath, entry.IsDirectory, entry.Depth)).ToArray();
    }

    private async ValueTask<MirrorPulseControlNamespaceMemberRetirementPreparation> PrepareNamespaceMemberRetirementAsync(
        NamespaceMemberPrepareRetirementArguments arguments, CancellationToken cancellationToken)
    {
        if (arguments.OperationId == Guid.Empty || arguments.MemberId == Guid.Empty)
            throw new ArgumentException("Operation and member IDs are required.", nameof(arguments));
        if (arguments.Recursive)
        {
            var batch = await _session.PrepareNamespaceRetirementBatchAsync(arguments.OperationId, arguments.MemberId, cancellationToken).ConfigureAwait(false);
            var root = batch.Entries.Single(entry => entry.MemberId == batch.MemberId);
            return new(batch.OperationId, batch.MemberId, root.RelativePath, root.IsDirectory, batch.PreparedAt, true, batch.Entries.Count);
        }
        var retirement = await _session.PrepareNamespaceMemberRetirementAsync(arguments.OperationId, arguments.MemberId, cancellationToken).ConfigureAwait(false);
        return new(retirement.OperationId, retirement.Intent.MemberId, retirement.Intent.RelativePath,
            retirement.Intent.IsDirectory, retirement.Intent.PreparedAt);
    }

    private async ValueTask<MirrorPulseControlNamespaceMemberRetirementResult> ExecuteNamespaceMemberRetirementAsync(
        NamespaceMemberRetirementArguments arguments, CancellationToken cancellationToken)
    {
        if (arguments.OperationId == Guid.Empty) throw new ArgumentException("A retirement operation ID is required.", nameof(arguments));
        if (arguments.Recursive)
            return MapRetirementBatch(await _session.ExecuteNamespaceRetirementBatchAsync(arguments.OperationId, cancellationToken).ConfigureAwait(false));
        var retirement = await _session.ExecuteNamespaceMemberRetirementAsync(arguments.OperationId, cancellationToken).ConfigureAwait(false);
        return new(retirement.OperationId, retirement.Intent.MemberId, retirement.Intent.RelativePath,
            retirement.Intent.IsDirectory, retirement.Phase.ToString(), retirement.NativeDeletedAt is not null,
            retirement.Phase == MirrorPulseNamespaceRetirementPhase.Completed);
    }

    private async ValueTask<MirrorPulseControlNamespaceMemberRetirementResult> ReadNamespaceMemberRetirementAsync(
        NamespaceMemberRetirementStatusArguments arguments, CancellationToken cancellationToken)
    {
        if (arguments.OperationId == Guid.Empty) throw new ArgumentException("A retirement operation ID is required.", nameof(arguments));
        if (arguments.Recursive)
            return MapRetirementBatch(await _session.ReadNamespaceRetirementBatchAsync(arguments.OperationId, cancellationToken).ConfigureAwait(false));
        var retirement = await _session.ReadNamespaceMemberRetirementAsync(arguments.OperationId, cancellationToken).ConfigureAwait(false);
        return new(retirement.OperationId, retirement.Intent.MemberId, retirement.Intent.RelativePath,
            retirement.Intent.IsDirectory, retirement.Phase.ToString(), retirement.NativeDeletedAt is not null,
            retirement.Phase == MirrorPulseNamespaceRetirementPhase.Completed);
    }

    private static MirrorPulseControlNamespaceMemberRetirementResult MapRetirementBatch(MirrorPulseNamespaceRetirementBatch batch)
    {
        var root = batch.Entries.Single(entry => entry.MemberId == batch.MemberId);
        bool completed = batch.Phase == MirrorPulseNamespaceRetirementBatchPhase.Completed;
        return new(batch.OperationId, batch.MemberId, root.RelativePath, root.IsDirectory, batch.Phase.ToString(),
            completed, completed, true, batch.Entries.Count);
    }

    private async ValueTask<MirrorPulseControlNamespaceMemberMovePreparation> PrepareNamespaceMemberMoveAsync(
        NamespaceMemberPrepareMoveArguments arguments, CancellationToken cancellationToken)
    {
        if (arguments.OperationId == Guid.Empty || arguments.MemberId == Guid.Empty || arguments.TargetParentMemberId == Guid.Empty)
            throw new ArgumentException("Operation, member and target parent IDs are required.", nameof(arguments));
        ArgumentException.ThrowIfNullOrWhiteSpace(arguments.TargetName);
        var intent = await _session.PrepareNamespaceMemberMoveAsync(arguments.OperationId, arguments.MemberId,
            arguments.TargetParentMemberId, arguments.TargetName, cancellationToken).ConfigureAwait(false);
        return new(intent.OperationId, intent.MemberId, intent.Target.ParentMemberId,
            intent.Source.RelativePath, intent.Target.RelativePath, intent.PreparedAt);
    }

    private async Task<MirrorPulseControlNamespaceMemberMoveResult> ExecuteNamespaceMemberMoveAsync(
        NamespaceMemberMoveArguments arguments, CancellationToken cancellationToken)
    {
        if (arguments.OperationId == Guid.Empty)
            throw new ArgumentException("A move operation ID is required.", nameof(arguments));
        MirrorPulseNamespaceMemberMoveCompletion completion = await _session.ExecuteNamespaceMemberMoveAsync(
            arguments.OperationId, cancellationToken).ConfigureAwait(false);
        return new(completion.OperationId, completion.ItemId, completion.RemoteId, completion.RelativePath,
            completion.IsDirectory, true, completion.IsDirectory, completion.OfficialRemoteRevision);
    }

    private async ValueTask<MirrorPulseControlNamespaceMemberMoveStatus> ReadNamespaceMemberMoveStatusAsync(
        NamespaceMemberMoveStatusArguments arguments, CancellationToken cancellationToken)
    {
        if (arguments.OperationId == Guid.Empty) throw new ArgumentException("A move operation ID is required.", nameof(arguments));
        MirrorPulseNamespaceMemberMoveStatus status = await _session.ReadNamespaceMemberMoveStatusAsync(
            arguments.OperationId, cancellationToken).ConfigureAwait(false);
        return new(status.OperationId, status.MemberId, status.IsDirectory, status.SourceRelativePath,
            status.TargetRelativePath, status.Phase, status.Started, status.NativeObserved,
            status.OfficialProjectionRecorded, status.CurrentNameCommitted);
    }

    private async Task<MirrorPulseControlNamespaceBirthRecoveryResult> ExecuteNamespaceBirthRecoveryAsync(
        NamespaceBirthRecoverArguments arguments, CancellationToken cancellationToken)
    {
        if (arguments.RecoveryId == Guid.Empty)
            throw new ArgumentException("A birth recovery action ID is required.", nameof(arguments));
        var result = await _session.ExecuteNamespaceBirthRecoveryAsync(arguments.RecoveryId, cancellationToken).ConfigureAwait(false);
        return new(result.Action.RecoveryId, result.Receipt.Outcome.ToString(), result.Receipt.CallbackCompleted,
            result.Receipt.Drained, result.Receipt.NativeIdentityPrepared, result.Receipt.DurableProjectionCommitted,
            result.Verification is not null);
    }

    private async Task<MirrorPulseHostStatus> StartRequestedAsync(
        HostLifecycleArguments arguments,
        CancellationToken cancellationToken)
    {
        if (_state == MirrorPulseLifecycleState.Created)
        {
            await StartAsync(cancellationToken).ConfigureAwait(false);
        }
        else if (_state == MirrorPulseLifecycleState.Failed)
        {
            throw new InvalidOperationException("The MirrorPulse Host failed during startup and must be restarted.");
        }

        return GetHostStatus();
    }

    private async Task<MirrorPulseControlSettings> UpdateSettingsAsync(
        MirrorPulseSettingsUpdateArguments update,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        await _settingsChanges.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (update.ResetPreferences || update.UnregisterEmptyRoot || update.Confirmed)
            {
                if (update == new MirrorPulseSettingsUpdateArguments(ResetPreferences: true, Confirmed: true))
                    return await SaveLocalSettingsAsync(new(Locale: "en-US", Theme: "System"), cancellationToken).ConfigureAwait(false);
                if (update == new MirrorPulseSettingsUpdateArguments(UnregisterEmptyRoot: true, Confirmed: true))
                    return await UnregisterEmptyRootAsync(cancellationToken).ConfigureAwait(false);
                throw new ArgumentException("Confirm a single maintenance action separately.", nameof(update));
            }

            if (update.StartWithWindows.HasValue)
            {
                if (update != new MirrorPulseSettingsUpdateArguments(StartWithWindows: update.StartWithWindows))
                    throw new ArgumentException("Change the Windows startup task separately from local settings.", nameof(update));
                var state = await EditionStartup.ReadAsync(update.StartWithWindows).ConfigureAwait(false);
                return ToControlSettings(_configuration, state);
            }

            return await SaveLocalSettingsAsync(update, cancellationToken).ConfigureAwait(false);
        }
        finally { _settingsChanges.Release(); }
    }

    private async Task<MirrorPulseControlSettings> UnregisterEmptyRootAsync(CancellationToken token)
    {
        await _deploymentChanges.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var settings = await ReadSettingsAsync(token).ConfigureAwait(false);
            var topology = await _catalog.ReadAdapterTopologyAsync(token).ConfigureAwait(false);
            var status = await ReadStatusAsync(token).ConfigureAwait(false);
            if (!IsRunning || settings.StartupState == "Unavailable" || settings.StartWithWindows ||
                topology.Instances.Count != 0 || topology.Roots.Count != 0 ||
                status.PendingUploads != 0 || status.PendingRemoteConflicts != 0 ||
                status.PendingUploadConflicts != 0 || status.BlockedOperationCount != 0 || status.BackgroundFailures is not null)
                throw new InvalidOperationException("Disable sign-in startup and clear deployments and pending work before disconnecting an empty edition.");

            _hostLease.EnsureHeld();
            _session.RequireEmptyOwnedRoot();
            token.ThrowIfCancellationRequested();
            _state = MirrorPulseLifecycleState.Stopping;
            try
            {
                await _session.DisconnectEmptyRootAsync().ConfigureAwait(false);
                return settings with { UnregisteredHostProcessId = Environment.ProcessId };
            }
            finally { _ = CancelAfterResponseAsync(); }
        }
        finally { _deploymentChanges.Release(); }
    }

    private async Task<MirrorPulseControlSettings> SaveLocalSettingsAsync(
        MirrorPulseSettingsUpdateArguments update, CancellationToken cancellationToken)
    {
        string locale = update.Locale ?? _configuration.Locale;
        if (!LocaleCode.TryParse(locale, out LocaleCode parsedLocale))
        {
            throw new ArgumentException("The locale is invalid.", nameof(update));
        }

        if (update.EnabledInstallations is not null || update.SyncRootDisplayName is not null || update.DeveloperMode.HasValue)
            throw new ArgumentException("Use deployment commands for startup and root names. Package trust is managed by the edition.", nameof(update));

        var next = new MirrorPulseConfiguration(
            MirrorPulseConfiguration.CurrentSchemaVersion,
            parsedLocale.Value,
            _configuration.DeveloperMode,
            false,
            _configuration.EnabledInstallations,
            _configuration.SyncRootDisplayName,
            update.Theme ?? _configuration.Theme);
        await _configurationStore.SaveAsync(next, cancellationToken).ConfigureAwait(false);
        _configuration = next;
        return await ReadSettingsAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<MirrorPulseControlDiagnosticsResult> CollectDiagnosticsAsync(
        DiagnosticsArguments arguments,
        Func<string, CancellationToken, Task>? beginCommit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        string outputPath = string.IsNullOrWhiteSpace(arguments.OutputPath)
            ? Path.Combine(_paths.DataRootPath, "diagnostics",
                $"mirrorpulse-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip")
            : Path.GetFullPath(arguments.OutputPath);
        if (!string.Equals(Path.GetExtension(outputPath), ".zip", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Diagnostic packages must use the .zip extension.", nameof(arguments));
        }

        var topology = await _catalog.ReadAdapterTopologyAsync(cancellationToken).ConfigureAwait(false);
        var events = new[]
        {
            new DiagnosticEvent(
                Guid.NewGuid(),
                "host",
                new Diagnostic("host.snapshot", "MirrorPulse Host diagnostic snapshot.",
                    DiagnosticSeverity.Information),
                DateTimeOffset.UtcNow,
                properties: new Dictionary<string, string>
                {
                    ["state"] = _state.ToString(),
                    ["processId"] = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["installationCount"] = topology.Installations.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["instanceCount"] = topology.Instances.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                })
        };
        string logDirectory = Path.Combine(_paths.DataRootPath, "logs");
        IReadOnlyList<string> logs = arguments.IncludeLogs && Directory.Exists(logDirectory)
            ? Directory.EnumerateFiles(logDirectory, "mirrorpulse.log*").ToArray()
            : [];
        string packagePath = await DiagnosticPackageExporter.ExportAsync(
            outputPath, events, logs, beginCommit, cancellationToken).ConfigureAwait(false);
        return new MirrorPulseControlDiagnosticsResult(
            packagePath, DateTimeOffset.UtcNow, arguments.IncludeLogs);
    }

    private static MirrorPulseControlSettings ToControlSettings(MirrorPulseConfiguration configuration, Windows.ApplicationModel.StartupTaskState? startup) =>
        new(configuration.SchemaVersion, configuration.Locale, false,
            EditionStartup.IsEnabled(startup), [], ProductInfo.Name, startup?.ToString() ?? "Unavailable",
            configuration.Theme, MirrorPulse.Core.Caching.TransferCacheDefaults.MaximumBytes,
            MirrorPulse.Core.Caching.TransferCacheDefaults.MinimumFreeBytes);

    private Task<MirrorPulseHostStatus> StopRequestedAsync(
        HostLifecycleArguments arguments,
        CancellationToken cancellationToken) =>
        RequestStopAsync("stop", arguments, cancellationToken);

    private Task<MirrorPulseHostStatus> RestartRequestedAsync(
        HostLifecycleArguments arguments,
        CancellationToken cancellationToken) =>
        RequestStopAsync("restart", arguments, cancellationToken);

    private Task<MirrorPulseHostStatus> RequestStopAsync(
        string action,
        HostLifecycleArguments arguments,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsRunning && _state is not (MirrorPulseLifecycleState.Starting or MirrorPulseLifecycleState.Stopping))
        {
            throw new InvalidOperationException("The MirrorPulse Host is not running.");
        }

        _requestedAction = action;
        _state = MirrorPulseLifecycleState.Stopping;
        _ = CancelAfterResponseAsync();
        return Task.FromResult(GetHostStatus());
    }

    private async Task CancelAfterResponseAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100)).ConfigureAwait(false);
            _shutdown.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task<MirrorPulseAppStatusResponse> InstallAdapterAsync(
        string packagePath,
        CancellationToken cancellationToken)
    {
        string source = Path.GetFullPath(packagePath.Trim());
        if (!string.Equals(Path.GetExtension(source), ".mpadapter", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The Host install command accepts only .mpadapter files.", nameof(packagePath));
        }

        string signaturePath = source + ".signature.json";
        string installationRoot = Path.Combine(_paths.DataRootPath, "adapters", "installed");
        InstalledAdapter installed = await _catalog.InstallSignedAdapterAsync(
            source, signaturePath, installationRoot, GetAdapterRuntimeIdentifier(), cancellationToken)
            .ConfigureAwait(false);
        return (await ReadStatusAsync(cancellationToken).ConfigureAwait(false)) with
        {
            InstalledAdapterId = installed.InstallId.ToString(),
        };
    }

    private static string GetAdapterRuntimeIdentifier() => System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture switch
    {
        System.Runtime.InteropServices.Architecture.X64 => "win-x64",
        System.Runtime.InteropServices.Architecture.Arm64 => "win-arm64",
        _ => throw new PlatformNotSupportedException("The Adapter process architecture is unsupported."),
    };

    private async Task<MirrorPulseAppStatusResponse> RefreshAsync(
        SyncRefreshArguments arguments,
        bool requireSuccess, CancellationToken cancellationToken)
    {
        MirrorPulseAdapterTopology topology = await _catalog.ReadAdapterTopologyAsync(cancellationToken)
            .ConfigureAwait(false);
        await Task.WhenAll(topology.Instances.Where(item => item.Enabled).Select(RefreshInstanceAsync)).ConfigureAwait(false);

        return await ReadStatusAsync(cancellationToken).ConfigureAwait(false);

        async Task RefreshInstanceAsync(AdapterInstance instance)
        {
            try { await _remotePoller.RefreshAsync(instance.InstanceId, arguments.Force, cancellationToken).ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or TimeoutException)
            {
                if (requireSuccess) throw;
                // The attempted root stores its safe reason and retry time. Return the status
                // of every deployment, including those that succeeded independently.
            }
        }
    }

    private async Task<MirrorPulseAppStatusResponse> CreateInstanceAsync(
        AdapterAuthorizationCoordinator authorization,
        MirrorPulseCreateInstanceRequest request,
        CancellationToken cancellationToken)
    {
        AdapterInstance instance;
        await _deploymentChanges.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            instance = await authorization.CreateAsync(request, request.AuthorizationIds, cancellationToken).ConfigureAwait(false);
            _topology = await _catalog.ReadAdapterTopologyAsync(_shutdown.Token).ConfigureAwait(false);
            await ApplyDeploymentLifecycleAsync(instance.InstanceId, instance.Enabled).ConfigureAwait(false);
        }
        finally { _deploymentChanges.Release(); }
        return (await ReadStatusAsync(cancellationToken).ConfigureAwait(false)) with
        {
            CreatedInstanceId = instance.InstanceId.ToString(),
        };
    }

    private async Task<MirrorPulseAppStatusResponse> ConfigureInstanceAsync(
        AdapterAuthorizationCoordinator authorization,
        InstanceId instanceId,
        InstanceConfigureArguments arguments,
        CancellationToken cancellationToken)
    {
        await _deploymentChanges.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await authorization.ConfigureWithInputAsync(instanceId, arguments.DisplayName,
                arguments.Configuration, arguments.RootLabels, arguments.Secret, arguments.RemoveCredential,
                arguments.SecretFields, arguments.ExpectedConfigurationRevision, arguments.AuthorizationIds, arguments.InputReference, cancellationToken).ConfigureAwait(false);
        }
        finally { _deploymentChanges.Release(); }
        return await ReadStatusAsync(cancellationToken).ConfigureAwait(false);
    }

    private Task<MirrorPulseControlConflictList> ReadConflictsAsync(
        ConflictListArguments arguments, CancellationToken cancellationToken) =>
        MirrorPulseConflictQueries.ReadAsync(_catalog, arguments, cancellationToken, _topology, _paths, _session.ReadRemoteChoicesAsync);

    private async Task<MirrorPulseControlOperation> GetOperationAsync(
        OperationIdArguments arguments,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(arguments.OperationId, out Guid id) || id == Guid.Empty)
            throw new ArgumentException("The operation ID is invalid.", nameof(arguments));
        if (await _catalog.ReadConflictRequestAsync(id, cancellationToken).ConfigureAwait(false) is { } entry)
            return new(id.ToString("D"), entry.Intent.Request.Action.ToString().ToLowerInvariant(),
                entry.Intent.Request.ConflictId.ToString("D"), entry.Result.State);
        MirrorPulseUserCommandRecord record = await _catalog.ReadUserCommandAsync(id, cancellationToken)
            .ConfigureAwait(false) ?? throw new OperationNotFoundException();
        return BackgroundReceipt(record);
    }

    private async Task<MirrorPulseControlOperation> WatchOperationAsync(
        OperationIdArguments arguments, CancellationToken token)
    {
        var current = await GetOperationAsync(arguments, token).ConfigureAwait(false);
        if (arguments.After is not { } after) return current;
        var page = await _catalog.ReadOperationEventsAsync(Guid.Parse(current.OperationId), after, token)
            .ConfigureAwait(false);
        if (page.Events.Count == 0)
        {
            return current with { Cursor = after };
        }
        var next = page.Events[0];
        if (next.State == "completed" && current.State != "completed")
            current = await GetOperationAsync(arguments, token).ConfigureAwait(false);
        return current with
        {
            State = next.State,
            Cursor = next.Cursor,
            Reset = page.Reset,
            ResultReference = next.State == "completed" ? current.ResultReference : null
        };
    }

    private async Task<MirrorPulseControlOperation> CancelOperationAsync(
        OperationIdArguments arguments,
        CancellationToken cancellationToken)
    {
        MirrorPulseControlOperation current = await GetOperationAsync(arguments, cancellationToken)
            .ConfigureAwait(false);
        if (await _catalog.ReadConflictRequestAsync(Guid.Parse(current.OperationId), cancellationToken).ConfigureAwait(false) is { } entry)
        {
            var result = await _conflictCommands.CancelAsync(entry, cancellationToken).ConfigureAwait(false);
            return current with { State = result.Result.State };
        }
        if (!current.Terminal && current.Action is MirrorPulseControlCommands.AdapterInstall or
            MirrorPulseControlCommands.SyncRefresh or MirrorPulseControlCommands.DiagnosticsCollect or
            MirrorPulseControlCommands.PinFile or MirrorPulseControlCommands.FreeSpace)
        {
            string response = await _background.CancelAsync(Guid.Parse(current.OperationId), cancellationToken).ConfigureAwait(false);
            var latest = await GetOperationAsync(arguments, cancellationToken).ConfigureAwait(false);
            return latest with { Cancellation = latest.Terminal ? "terminal" : response };
        }
        // A legacy receipt has no live cancellation owner. Never rewrite an effect
        // as cancelled simply because a client asked us to stop it.
        return current with { Cancellation = current.Terminal ? "terminal" : "too-late" };
    }

    private async Task<MirrorPulseAppStatusResponse> RemoveAdapterAsync(
        AdapterRemoveArguments arguments,
        CancellationToken cancellationToken)
    {
        MirrorPulseAdapterTopology topology = await _catalog.ReadAdapterTopologyAsync(cancellationToken)
            .ConfigureAwait(false);
        InstallId installId;
        if (arguments.InstallId is not null)
        {
            installId = InstallId.Parse(arguments.InstallId);
        }
        else if (InstallId.TryParse(arguments.AdapterId, out InstallId direct))
        {
            installId = direct;
        }
        else if (AdapterId.TryParse(arguments.AdapterId, out AdapterId adapterId))
        {
            InstalledAdapter[] matches = topology.Installations.Where(item => item.AdapterId == adapterId).ToArray();
            if (matches.Length != 1)
                throw new InvalidOperationException("Specify --install-id when an Adapter has multiple installations.");
            installId = matches[0].InstallId;
        }
        else
        {
            throw new ArgumentException("The Adapter or installation ID is invalid.", nameof(arguments));
        }

        await _deploymentChanges.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (arguments.Purge)
                throw new ArgumentException("Package removal cannot purge deployment data.", nameof(arguments));
            var selected = topology.Installations.SingleOrDefault(item => item.InstallId == installId)
                ?? throw new FileNotFoundException("The selected installation is not registered.");
            if (arguments.InstallId is not null &&
                (!AdapterId.TryParse(arguments.AdapterId, out var requested) || requested != selected.AdapterId))
                throw new ArgumentException("The installation belongs to another Adapter.", nameof(arguments));
            if (_workers.IsInstallationInUse(installId))
                throw new InvalidOperationException("Stop the Worker using this version before removing it.");

            await _catalog.RemoveInstallationAsync(installId, cancellationToken).ConfigureAwait(false);
            _topology = await _catalog.ReadAdapterTopologyAsync(CancellationToken.None).ConfigureAwait(false);
            int pending = await _catalog.RecoverInstallationCleanupAsync(
                Path.Combine(_paths.DataRootPath, "adapters", "installed"), installId, CancellationToken.None).ConfigureAwait(false);
            if (pending != 0)
                throw new IOException("The installation was removed. Locked files will be cleaned at the next Host startup.");
        }
        finally { _deploymentChanges.Release(); }
        return await ReadStatusAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private Task? _reminderLoop;

    private async Task RunRemindersAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            do
            {
                try
                {
                    foreach (var (id, stamp) in await _catalog.ReadDueConflictRemindersAsync(DateTimeOffset.UtcNow, token).ConfigureAwait(false))
                    {
                        var item = await _catalog.FindPendingConflictAsync(id, token).ConfigureAwait(false);
                        if (item is not null) await _systemNotifications.PublishAsync(item, token).ConfigureAwait(false);
                        await _catalog.CompleteReminderAsync(id, stamp, token).ConfigureAwait(false);
                    }
                }
                catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
                {
                    // Retain the original snooze until the next timer tick.
                }
            } while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task<MirrorPulseAppStatusResponse> SnoozeConflictAsync(
        Guid conflictId,
        CancellationToken cancellationToken)
    {
        if (await _catalog.FindPendingConflictAsync(conflictId, cancellationToken).ConfigureAwait(false) is null)
        {
            throw new FileNotFoundException("The pending conflict notification was not found.");
        }

        await _catalog.SetConflictSnoozedAsync(conflictId, true, cancellationToken)
            .ConfigureAwait(false);
        return await ReadStatusAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<MirrorPulseAppStatusResponse> SetInstanceEnabledAsync(
        InstanceId instanceId,
        bool enabled,
        CancellationToken cancellationToken)
    {
        await _deploymentChanges.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = await _catalog.ReadAdapterTopologyAsync(cancellationToken).ConfigureAwait(false);
            var existing = current.Instances.SingleOrDefault(item => item.InstanceId == instanceId)
                ?? throw new FileNotFoundException("The deployment does not exist.");
            if (existing.Enabled != enabled || (enabled && !_workers.IsConnected(instanceId) &&
                !_workers.IsQuarantined(instanceId) && current.Roots.Any(root => root.InstanceId == instanceId &&
                    root.State == RootRegistrationState.Active && !_namespaceWork.IsAdmitted(root.RootId))))
            {
                _topology = await _catalog.SetInstanceEnabledAsync(instanceId, enabled, cancellationToken).ConfigureAwait(false);
                // Finish a committed change even when the requesting client disconnects.
                await ApplyDeploymentLifecycleAsync(instanceId, enabled).ConfigureAwait(false);
            }
        }
        finally { _deploymentChanges.Release(); }
        return await ReadStatusAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task ApplyDeploymentLifecycleAsync(InstanceId instanceId, bool enabled)
    {
        var token = _shutdown.Token;
        _remotePoller.SetEnabled(instanceId, false);
        if (!enabled) await _workers.StopInstanceAsync(instanceId, token).ConfigureAwait(false);
        foreach (var root in _topology.Roots.Where(item => item.InstanceId == instanceId &&
            item.State is RootRegistrationState.Active or RootRegistrationState.Disabled))
            await _session.RefreshDeploymentRootAsync(root, token).ConfigureAwait(false);
        if (!enabled) return;
        await _workers.StartInstanceAsync(instanceId, retry: false, token).ConfigureAwait(false);
        try { await _session.WaitForReconnectJournalAsync(instanceId, token).ConfigureAwait(false); }
        finally { if (!token.IsCancellationRequested) _remotePoller.SetEnabled(instanceId, true); }
    }

    private async Task<MirrorPulseAppStatusResponse> SelectInstallationAsync(
        InstanceId instanceId,
        InstallId installId,
        CancellationToken cancellationToken)
    {
        await _deploymentChanges.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await _workers.SelectInstallationAsync(instanceId, installId, cancellationToken).ConfigureAwait(false); }
        finally { _deploymentChanges.Release(); }
        return await ReadStatusAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<MirrorPulseAppStatusResponse> SubmitConflictAsync(ConflictResolveArguments arguments, CancellationToken token)
    {
        var commandId = arguments.CommandId ?? Guid.NewGuid();
        var side = arguments.PreservedSide;
        if (arguments.Action == MirrorPulseConflictAction.KeepBoth)
        {
            var retained = await _catalog.ReadConflictRequestAsync(commandId, token).ConfigureAwait(false);
            if (retained is null && arguments.PreservedPath is { } destination)
                new MirrorPulseConflictCopyStore(_paths).ValidateExportPath(destination);
            if (side is null)
            {
                var conflict = retained?.Intent.Original ?? await _catalog.FindPendingConflictAsync(arguments.ConflictId, token).ConfigureAwait(false);
                if (conflict?.Source == MirrorPulseConflictSource.CfSharpRemote &&
                    (retained is null || retained.Intent.Request.Side == MirrorPulseConflictPreservedSide.Remote))
                    side = MirrorPulseConflictPreservedSide.Remote;
            }
        }
        var request = new ConflictRequest(commandId, arguments.ConflictId, arguments.Action, side, arguments.PreservedPath);
        var command = await _conflictCommands.SubmitAsync(request, token).ConfigureAwait(false);
        return (await ReadStatusAsync(token).ConfigureAwait(false)) with { ConflictCommand = command };
    }

    private async Task<MirrorPulseConflictCommandResult> ResolveConflictCoreAsync(ConflictRequestIntent intent,
        CancellationToken cancellationToken)
    {
        Guid conflictId = intent.Request.ConflictId;
        var action = intent.Request.Action;
        if (intent.Original.Source != MirrorPulseConflictSource.Upload &&
            action is MirrorPulseConflictAction.DeleteRemote or MirrorPulseConflictAction.DeleteLocal or MirrorPulseConflictAction.Retry)
            throw new NotSupportedException("This action requires an original upload journal entry.");
        MirrorPulseConflictCommandResult command;
        if (intent.Original.Source == MirrorPulseConflictSource.Upload)
        {
            MirrorPulseConflictResolution resolution = await _session.ApplyUploadConflictAsync(conflictId, action, intent, cancellationToken)
                .ConfigureAwait(false);
            MirrorPulseUserCommandRecord record = await _catalog.ReadUserCommandAsync(resolution.ResolutionId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException("The conflict command outcome was not persisted.");
            command = record.State == "preserved"
                ? new(resolution.ResolutionId, conflictId, "failed", resolution.PreservedPath, "DirectoryPreservedDecisionRequired")
                : new(resolution.ResolutionId, conflictId, record.State, resolution.PreservedPath);
            if (command.State == "resolved") _conflictCenter.Remove(conflictId);
        }
        else
        {
            MirrorPulseRemoteConflictActionOutcome outcome =
                await _session.ApplyRemoteConflictAsync(conflictId, action, _catalog,
                    intent, cancellationToken).ConfigureAwait(false);
            if (outcome.Resolved)
            {
                _conflictCenter.Remove(conflictId);
            }
            command = new(outcome.CommandId, conflictId, outcome.Resolved ? "resolved" : outcome.CommandQueued ? "pending" : "failed",
                outcome.PreservedPath, !outcome.Resolved && !outcome.CommandQueued ? "ConflictApplyFailed" : null);
        }

        return command;
    }

}
