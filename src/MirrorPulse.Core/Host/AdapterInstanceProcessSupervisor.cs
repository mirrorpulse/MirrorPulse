using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json;
using MirrorPulse.Adapter.Sdk;
using MirrorPulse.Core.Caching;
using MirrorPulse.Core.CloudFiles;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Diagnostics;
using MirrorPulse.Core.Security;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Transport;
using MirrorPulse.Core.Workers;

namespace MirrorPulse.Core.Host;

/// <summary>Owns one isolated process and current-user control pipe per enabled Adapter instance.</summary>
public sealed partial class AdapterInstanceProcessSupervisor :
    IMirrorPulseWorkerRangeTransport, IMirrorPulseWorkerUploadTransport,
    IMirrorPulseWorkerStatTransport, IMirrorPulseWorkerDirectoryPageSource,
    IMirrorPulseWorkerMutationTransport, IMirrorPulseOriginalDirectoryRetirementTransport,
    IMirrorPulseAtomicDirectoryDeletionTransport, IMirrorPulseDirectoryTransferDeletionTransport,
    IAsyncDisposable
{
    private static readonly WorkerRestartPolicy RestartPolicy = new(3, TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(1));
    private readonly MirrorPulseProductCatalog _catalog;
    private readonly TransferCacheBudget _budget = new();

    private static string SessionRoot(AdapterInstance instance) =>
        Path.Combine(instance.TransferCacheDirectory, "mp-sessions-v1");
    private readonly ISecureCredentialStore _credentials;
    private readonly Func<InstanceId, JsonElement, CancellationToken, ValueTask>? _remoteBatch;
    private readonly Action<InstanceId>? _workerConnected;
    private readonly LocalRollingLogWriter? _log;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly ConcurrentDictionary<InstanceId, AdapterWorkerReadRangeClient> _connected = new();
    private readonly ConcurrentDictionary<InstanceId, ReadyWorker> _ready = new();
    private readonly ConcurrentDictionary<InstanceId, AdapterWorkerUploadClient> _uploads = new();
    private readonly ConcurrentDictionary<InstanceId, AdapterWorkerStatClient> _stats = new();
    private readonly ConcurrentDictionary<InstanceId, AdapterWorkerUpdateClient> _updateChecks = new();
    private readonly ConcurrentDictionary<InstanceId, AdapterWorkerDirectoryPageClient> _directories = new();
    private readonly ConcurrentDictionary<InstanceId, AdapterWorkerMutationClient> _mutations = new();
    private readonly ConcurrentDictionary<InstanceId, SemaphoreSlim> _instanceOperations = new();
    private readonly ConcurrentDictionary<InstanceId, DeploymentHealthSnapshot> _reportedHealth = new();
    private sealed record Run(CancellationTokenSource Stop, Task Completion)
    {
        public CancellationToken Token { get; } = Stop.Token;
    }
    private readonly ConcurrentDictionary<InstanceId, Run> _workers = new();
    private readonly ConcurrentDictionary<InstanceId, byte> _quarantined = new();
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private bool _started;

    public AdapterInstanceProcessSupervisor(
        MirrorPulseProductCatalog catalog,
        ISecureCredentialStore credentials,
        Func<InstanceId, JsonElement, CancellationToken, ValueTask>? remoteBatch = null,
        string? diagnosticsDirectory = null,
        Action<InstanceId>? workerConnected = null)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _remoteBatch = remoteBatch;
        _workerConnected = workerConnected;
        _log = diagnosticsDirectory is null ? null : new(diagnosticsDirectory);
    }

    public async Task StartAsync(MirrorPulseAdapterTopology topology)
    {
        ArgumentNullException.ThrowIfNull(topology);
        if (_started)
        {
            throw new InvalidOperationException("The Adapter process supervisor is already running.");
        }

        WorkerPersistentStateDirectory.RequireSeparateCaches(_catalog.WorkerStateRootPath, topology.Instances);
        foreach (var instance in topology.Instances)
            new CacheLeaseCleanupService(SessionRoot(instance)).Recover(instance.InstanceId);
        _started = true;
        foreach (AdapterInstance instance in topology.Instances.Where(item => !item.Enabled))
        {
            await SetPhaseAsync(instance.InstanceId, "Offline", _shutdown.Token).ConfigureAwait(false);
        }

        foreach (var instance in topology.Instances.Where(item => item.Enabled))
            await LaunchAsync(topology, instance).ConfigureAwait(false);
    }

    // Launch schedules supervision. Only a published Connected handshake
    // authorizes a maintenance read against the selected installation.
    public async Task WaitForMaintenanceConnectionsAsync(MirrorPulseAdapterTopology topology, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, _shutdown.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        var required = topology.Instances.Where(instance => instance.Enabled).ToArray();
        try
        {
            while (true)
            {
                deadline.Token.ThrowIfCancellationRequested();
                bool ready = true;
                foreach (var instance in required)
                {
                    var id = instance.InstanceId;
                    if (!_workers.TryGetValue(id, out var run) || run.Completion.IsCompleted ||
                        run.Token.IsCancellationRequested || IsQuarantined(id))
                        throw new AdapterWorkerOperationException("Offline");
                    var connection = ReadConnection(id);
                    if (connection is null) ready = false;
                    else if (connection.InstallId != instance.InstallId || connection.ConfigurationRevision != instance.ConfigurationRevision)
                        throw new InvalidOperationException("The active Adapter configuration changed.");
                }
                if (ready) return;
                await Task.Delay(50, deadline.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && !_shutdown.IsCancellationRequested)
        {
            throw new TimeoutException("The Adapter connection did not become ready for maintenance.");
        }
    }

    public bool IsQuarantined(InstanceId id) => _quarantined.ContainsKey(id);

    public bool HasFailures => !_quarantined.IsEmpty || _workers.Values.Any(run =>
        run.Completion.IsCompleted && !run.Stop.IsCancellationRequested);

    private async Task LaunchAsync(MirrorPulseAdapterTopology topology, AdapterInstance instance)
    {
        var id = instance.InstanceId;
        if (await _catalog.WorkerQuarantineAsync(id, null, _shutdown.Token).ConfigureAwait(false))
        {
            _quarantined[id] = 0;
            await SetPhaseAsync(id, "Quarantined", _shutdown.Token, "WorkerRestartLimitReached").ConfigureAwait(false);
            return;
        }
        var package = topology.Installations.Single(item => item.InstallId == instance.InstallId);
        if (AdapterDeploymentHealth.Read(package, instance, [], null).Any(issue => issue.RequiresConfiguration))
        {
            await SetPhaseAsync(id, "Needs configuration", _shutdown.Token).ConfigureAwait(false);
            return;
        }
        var stop = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        _workers[id] = new(stop, SuperviseInstanceAsync(topology, instance, stop.Token));
    }

    private async Task DrainAsync(InstanceId id)
    {
        if (!_workers.TryGetValue(id, out var run)) return;
        await run.Stop.CancelAsync().ConfigureAwait(false);
        await run.Completion.ConfigureAwait(false);
        _workers.TryRemove(id, out _);
        run.Stop.Dispose();
    }

    public async Task StopInstanceAsync(InstanceId id, CancellationToken token)
    {
        await _lifecycle.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await DrainAsync(id).ConfigureAwait(false);
            _quarantined.TryRemove(id, out _); // Persistent hold is checked again on enable.
            _reportedHealth.TryRemove(id, out _);
            await SetPhaseAsync(id, "Offline", _shutdown.Token).ConfigureAwait(false);
        }
        finally { _lifecycle.Release(); }
    }

    public async Task StartInstanceAsync(InstanceId id, bool retry, CancellationToken token)
    {
        await _lifecycle.WaitAsync(token).ConfigureAwait(false);
        try
        {
            _shutdown.Token.ThrowIfCancellationRequested();
            var topology = await _catalog.ReadAdapterTopologyAsync(token).ConfigureAwait(false);
            var instance = topology.Instances.SingleOrDefault(item => item.InstanceId == id)
                ?? throw new FileNotFoundException("The deployment does not exist.");
            if (!instance.Enabled) throw new InvalidOperationException("Enable the deployment before starting its Worker.");
            WorkerPersistentStateDirectory.RequireSeparateCaches(_catalog.WorkerStateRootPath, topology.Instances);
            if (_workers.TryGetValue(id, out var existing) && !existing.Completion.IsCompleted)
            {
                if (retry) throw new InvalidOperationException("The Worker is already running or restarting.");
                return;
            }
            await DrainAsync(id).ConfigureAwait(false);
            if (retry)
            {
                await _catalog.WorkerQuarantineAsync(id, false, token).ConfigureAwait(false);
                _quarantined.TryRemove(id, out _);
            }
            await LaunchAsync(topology, instance).ConfigureAwait(false);
        }
        finally { _lifecycle.Release(); }
    }

    public ValueTask<Stream> ReadRangeAsync(
        MirrorPulseWorkerReadRangeRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ReadRangeCoreAsync(request, cancellationToken);
    }

    /// <summary>Returns the actual connected channel version; a manifest claim cannot substitute for negotiation.</summary>
    public int GetConnectedProtocolVersion(InstanceId instanceId) =>
        IsConnected(instanceId) && _connected.TryGetValue(instanceId, out var channel) ? channel.ProtocolVersion :
            throw new AdapterWorkerOperationException("Offline");

    /// <summary>Observes the live negotiated Worker after its Connected frame, independently of journal/progress status.</summary>
    public bool IsInstallationInUse(InstallId id) =>
        _ready.Values.Any(worker => worker.Connection.InstallId == id);

    public bool IsConnected(InstanceId instanceId) => ReadConnection(instanceId) is not null;

    public MirrorPulseWorkerConnection? ReadConnection(InstanceId instanceId) =>
        !_shutdown.IsCancellationRequested && _workers.TryGetValue(instanceId, out var run) &&
        !run.Token.IsCancellationRequested && _ready.TryGetValue(instanceId, out var ready) ? ready.Connection : null;

    internal async Task<JsonElement> CheckUpdateAsync(AdapterInstance instance, CancellationToken cancellationToken)
    {
        if (!IsConnected(instance.InstanceId) || !_updateChecks.TryGetValue(instance.InstanceId, out var update) ||
            update.InstallId != instance.InstallId)
            throw new AdapterWorkerOperationException("Offline");
        if (!update.IsSupported) throw new NotSupportedException("This Adapter does not offer update checks.");
        return await update.CheckAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Returns only issues reported for the deployment's current package and form revision.</summary>
    public IReadOnlyList<AdapterHealthIssue> ReadReportedHealth(AdapterInstance instance) =>
        instance.Enabled && _reportedHealth.TryGetValue(instance.InstanceId, out var reported) &&
        instance.InstallId == reported.InstallId && instance.ConfigurationRevision == reported.ConfigurationRevision
            ? reported.Issues : [];

    public ValueTask<string> UploadAsync(
        MirrorPulseWorkerUploadRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return UploadCoreAsync(request, cancellationToken);
    }

    public ValueTask<string?> StatAsync(
        MirrorPulseWorkerStatRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return StatCoreAsync(request, cancellationToken);
    }

    public ValueTask<MirrorPulseWorkerDirectoryPage> ReadDirectoryPageAsync(
        MirrorPulseWorkerDirectoryPageRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ReadDirectoryPageCoreAsync(request, cancellationToken);
    }

    public ValueTask<string?> DeleteAsync(
        MirrorPulseWorkerDeleteRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return MutateDeleteCoreAsync(request, cancellationToken);
    }

    public ValueTask<string> MoveAsync(
        MirrorPulseWorkerMoveRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return MutateMoveCoreAsync(request, cancellationToken);
    }

    public async ValueTask<string> CreateDirectoryAsync(MirrorPulseWorkerCreateDirectoryRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_mutations.TryGetValue(request.InstanceId, out AdapterWorkerMutationClient? client) ||
            !_instanceOperations.TryGetValue(request.InstanceId, out SemaphoreSlim? operation))
            throw new AdapterWorkerOperationException("Disconnected");
        await operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await client.CreateDirectoryAsync(request, cancellationToken).ConfigureAwait(false); }
        finally { operation.Release(); }
    }

    public async ValueTask PrepareDirectoryCopyAsync(MirrorPulseWorkerPrepareDirectoryCopyRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_mutations.TryGetValue(request.InstanceId, out var client) ||
            !_instanceOperations.TryGetValue(request.InstanceId, out var operation))
            throw new AdapterWorkerOperationException("Disconnected");
        await operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await client.PrepareDirectoryCopyAsync(request, cancellationToken).ConfigureAwait(false); }
        finally { operation.Release(); }
    }

    public async ValueTask<AdapterOwnedChildEffectReceipt> RetireOriginalDirectoryAsync(
        AdapterDirectoryRetirementRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var retained = await _catalog.StartOriginalDirectoryRetirementAsync(request, cancellationToken).ConfigureAwait(false);
        if (retained.Receipt is { } accepted) return accepted;
        Guid operationId = retained.Request.Operation.OperationId;
        var instanceId = new InstanceId(retained.Request.Retirement.OriginalDirectory.InstanceId);
        if (!IsConnected(instanceId) || !_mutations.TryGetValue(instanceId, out var client) ||
            !_instanceOperations.TryGetValue(instanceId, out var operation))
            throw new AdapterWorkerOperationException("Disconnected");

        await operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = await _catalog.ReadOriginalDirectoryRetirementAsync(operationId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException("The original directory retirement request disappeared.");
            if (current.Receipt is { } completed) return completed;
            var receipt = await client.RetireOriginalDirectoryAsync(current.Request, cancellationToken).ConfigureAwait(false);
            return await _catalog.AcceptOriginalDirectoryRetirementAsync(operationId, receipt, cancellationToken).ConfigureAwait(false);
        }
        finally { operation.Release(); }
    }

    bool IMirrorPulseAtomicDirectoryDeletionTransport.SupportsAtomicDirectoryDeletion(InstanceId instanceId) =>
        SupportsAtomicDirectoryDeletion(instanceId);

    ValueTask<AdapterAtomicDirectoryDeletionReceipt> IMirrorPulseAtomicDirectoryDeletionTransport.ExecuteAtomicDirectoryDeletionAsync(
        AdapterDirectoryAdmissionRequest original, CancellationToken token,
        IReadOnlyList<MirrorPulse.Core.Sync.MirrorPulseWorkerChangeCommand>? originals) =>
        ExecuteAtomicDirectoryDeletionAsync(original, token, originals);

    internal async ValueTask<AdapterAtomicDirectoryDeletionReceipt> ExecuteAtomicDirectoryDeletionAsync(
        AdapterDirectoryAdmissionRequest original, CancellationToken token,
        IReadOnlyList<MirrorPulse.Core.Sync.MirrorPulseWorkerChangeCommand>? originals = null)
    {
        ArgumentNullException.ThrowIfNull(original);
        original = AdapterProtocolJson.Decode<AdapterDirectoryAdmissionRequest>(AdapterProtocolJson.Encode(original));
        original.Validate();
        var retained = await _catalog.ReadAtomicDirectoryBatchAsync(original.AdmissionId, token).ConfigureAwait(false);
        if (retained is not null && retained.Request.OriginalRequest.RequestFingerprint != original.RequestFingerprint)
            throw new InvalidDataException("The original atomic directory admission request changed.");
        if (retained?.Receipt is { } accepted) return accepted;
        var instanceId = new InstanceId(original.InstanceId);
        if (!IsConnected(instanceId) || !_mutations.TryGetValue(instanceId, out var client) ||
            !_instanceOperations.TryGetValue(instanceId, out var gate))
            throw new AdapterWorkerOperationException("Disconnected");

        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            retained = await _catalog.ReadAtomicDirectoryBatchAsync(original.AdmissionId, token).ConfigureAwait(false);
            if (retained is not null && retained.Request.OriginalRequest.RequestFingerprint != original.RequestFingerprint)
                throw new InvalidDataException("The original atomic directory admission request changed.");
            if (retained?.Receipt is { } completed) return completed;
            client.RequireAtomicDirectorySupport(original);
            if (retained is null)
            {
                var admission = await client.AdmitAtomicDirectoryAsync(original, token).ConfigureAwait(false);
                retained = await _catalog.StartAtomicDirectoryBatchAsync(original, admission, token, originals).ConfigureAwait(false);
            }
            if (retained.Receipt is { } alreadyAccepted) return alreadyAccepted;
            var receipt = await client.DeleteAtomicDirectoryAsync(retained.Request, token).ConfigureAwait(false);
            return await _catalog.AcceptAtomicDirectoryBatchAsync(original.AdmissionId, receipt, token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    internal bool SupportsAtomicDirectoryDeletion(InstanceId instanceId) => IsConnected(instanceId) &&
        _mutations.TryGetValue(instanceId, out var client) && client.SupportsAtomicDirectoryDeletion;

    bool IMirrorPulseDirectoryTransferDeletionTransport.SupportsDirectoryTransferDeletion(InstanceId instanceId) =>
        SupportsAtomicDirectoryDeletion(instanceId);

    ValueTask<AdapterDirectoryAdmission> IMirrorPulseDirectoryTransferDeletionTransport.AdmitDirectoryTransferSourceAsync(
        AdapterDirectoryAdmissionRequest original, CancellationToken token) =>
        RunDirectoryTransferSourceOperationAsync(new(original.InstanceId), (client, stop) => client.AdmitAtomicDirectoryAsync(original, stop), token);

    ValueTask<AdapterAtomicDirectoryDeletionReceipt> IMirrorPulseDirectoryTransferDeletionTransport.DeleteDirectoryTransferSourceAsync(
        AdapterAtomicDirectoryDeletionRequest original, CancellationToken token) =>
        RunDirectoryTransferSourceOperationAsync(new(original.OriginalRequest.InstanceId),
            (client, stop) => client.DeleteAtomicDirectoryAsync(original, stop), token);

    private async ValueTask<T> RunDirectoryTransferSourceOperationAsync<T>(InstanceId instanceId,
        Func<AdapterWorkerMutationClient, CancellationToken, ValueTask<T>> operation, CancellationToken token)
    {
        if (!IsConnected(instanceId) || !_mutations.TryGetValue(instanceId, out var client) ||
            !_instanceOperations.TryGetValue(instanceId, out var gate))
            throw new AdapterWorkerOperationException("Disconnected");
        await gate.WaitAsync(token).ConfigureAwait(false);
        try { return await operation(client, token).ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    public bool SupportsDurableDirectoryMove(InstanceId instanceId) => IsConnected(instanceId) &&
        _mutations.TryGetValue(instanceId, out var client) && client.SupportsDurableDirectoryMove;

    public bool SupportsDurableDirectoryCopy(InstanceId instanceId, string rootKey) => !_shutdown.IsCancellationRequested &&
        _ready.TryGetValue(instanceId, out var ready) && ready.Channel.Protocol?.SupportsDurableDirectoryCopy(rootKey) == true;

    public bool SupportsDurableDirectoryCopyPreparation(InstanceId instanceId, string rootKey) => !_shutdown.IsCancellationRequested &&
        _ready.TryGetValue(instanceId, out var ready) && ready.Channel.Protocol?.SupportsDurableDirectoryCopyPreparation(rootKey) == true;

    private async ValueTask<Stream> ReadRangeCoreAsync(
        MirrorPulseWorkerReadRangeRequest request,
        CancellationToken cancellationToken)
    {
        if (!_connected.TryGetValue(request.InstanceId, out AdapterWorkerReadRangeClient? client) ||
            !_instanceOperations.TryGetValue(request.InstanceId, out SemaphoreSlim? operation))
        {
            throw new AdapterWorkerOperationException("Offline");
        }

        await operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await client.ReadRangeAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            operation.Release();
        }
    }

    private async ValueTask<string> UploadCoreAsync(
        MirrorPulseWorkerUploadRequest request,
        CancellationToken cancellationToken)
    {
        if (!_workers.TryGetValue(request.InstanceId, out var run) || !IsConnected(request.InstanceId) ||
            !_uploads.TryGetValue(request.InstanceId, out AdapterWorkerUploadClient? client) ||
            !_instanceOperations.TryGetValue(request.InstanceId, out SemaphoreSlim? operation))
        {
            throw AdapterWorkerOperationException.OfflineBeforeDispatch();
        }

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, run.Token);
        try
        {
            await operation.WaitAsync(lifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (run.Token.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw AdapterWorkerOperationException.OfflineBeforeDispatch();
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (run.Token.IsCancellationRequested)
                throw AdapterWorkerOperationException.OfflineBeforeDispatch();
            return await client.UploadAsync(request, lifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (run.Token.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // A deployment stop is a retryable disconnect, never cancellation of the shared journal pump.
            throw new AdapterWorkerOperationException("Offline");
        }
        finally { operation.Release(); }
    }

    private async ValueTask<string?> StatCoreAsync(
        MirrorPulseWorkerStatRequest request,
        CancellationToken cancellationToken)
    {
        if (!_stats.TryGetValue(request.InstanceId, out AdapterWorkerStatClient? client) ||
            !_instanceOperations.TryGetValue(request.InstanceId, out SemaphoreSlim? operation))
        {
            throw new AdapterWorkerOperationException("Offline");
        }

        await operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await client.StatAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            operation.Release();
        }
    }

    private async ValueTask<MirrorPulseWorkerDirectoryPage> ReadDirectoryPageCoreAsync(
        MirrorPulseWorkerDirectoryPageRequest request,
        CancellationToken cancellationToken)
    {
        if (!_directories.TryGetValue(request.InstanceId, out AdapterWorkerDirectoryPageClient? client) ||
            !_instanceOperations.TryGetValue(request.InstanceId, out SemaphoreSlim? operation))
        {
            throw new AdapterWorkerOperationException("Offline");
        }

        await operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await client.ReadDirectoryPageAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            operation.Release();
        }
    }

    private async ValueTask<string?> MutateDeleteCoreAsync(
        MirrorPulseWorkerDeleteRequest request,
        CancellationToken cancellationToken)
    {
        if (!_mutations.TryGetValue(request.InstanceId, out AdapterWorkerMutationClient? client) ||
            !_instanceOperations.TryGetValue(request.InstanceId, out SemaphoreSlim? operation))
        {
            throw new AdapterWorkerOperationException("Offline");
        }

        await operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await client.DeleteAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            operation.Release();
        }
    }

    private async ValueTask<string> MutateMoveCoreAsync(
        MirrorPulseWorkerMoveRequest request,
        CancellationToken cancellationToken)
    {
        if (!_mutations.TryGetValue(request.InstanceId, out AdapterWorkerMutationClient? client) ||
            !_instanceOperations.TryGetValue(request.InstanceId, out SemaphoreSlim? operation))
        {
            throw new AdapterWorkerOperationException("Offline");
        }

        await operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await client.MoveAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            operation.Release();
        }
    }

    private async Task SuperviseInstanceAsync(
        MirrorPulseAdapterTopology topology,
        AdapterInstance instance,
        CancellationToken cancellationToken)
    {
        var restart = new WorkerRestartCoordinator(RestartPolicy);
        try
        {
            while (await RunInstanceAsync(topology, instance, cancellationToken).ConfigureAwait(false))
            {
                await SetPhaseAsync(instance.InstanceId, "Restarting", cancellationToken, "WorkerDisconnected")
                    .ConfigureAwait(false);
                var decision = await restart.WaitForRestartAsync(DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
                if (!decision.Allowed)
                {
                    await _catalog.WorkerQuarantineAsync(instance.InstanceId, true, CancellationToken.None).ConfigureAwait(false);
                    _quarantined[instance.InstanceId] = 0;
                    await SetPhaseAsync(instance.InstanceId, "Quarantined", cancellationToken, "WorkerRestartLimitReached")
                        .ConfigureAwait(false);
                    return;
                }

                topology = await _catalog.ReadAdapterTopologyAsync(cancellationToken).ConfigureAwait(false);
                // A disconnected session may belong to a deployment whose requested
                // state changed while its previous process was shutting down.
                if (!topology.Instances.Any(current => current.InstanceId == instance.InstanceId && current.Enabled &&
                    current.InstallId == instance.InstallId && current.ConfigurationRevision == instance.ConfigurationRevision))
                    return;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task<bool> RunInstanceAsync(
        MirrorPulseAdapterTopology topology,
        AdapterInstance instance,
        CancellationToken cancellationToken)
    {
        var observation = new WorkerSessionFailureObservation();
        WorkerSessionId sessionId = WorkerSessionId.New();
        LogField[]? failureObservation = null;
        bool connected = false;
        try
        {
            _reportedHealth.TryRemove(instance.InstanceId, out _);
            await SetPhaseAsync(instance.InstanceId, "Starting", cancellationToken).ConfigureAwait(false);
            string runtimeIdentifier = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture switch
            {
                System.Runtime.InteropServices.Architecture.X64 => "win-x64",
                System.Runtime.InteropServices.Architecture.Arm64 => "win-arm64",
                _ => throw new PlatformNotSupportedException("The Adapter process architecture is unsupported."),
            };
            string pipeName = WorkerLaunchNonce.CreatePipeName();
            string[] arguments = ["--instance-id", instance.InstanceId.ToString(),
                "--worker-session-id", sessionId.ToString(), "--pipe-name", pipeName];
            AdapterInstanceWorkerPayload payload = AdapterInstanceWorkerLaunchResolver.Resolve(
                topology, instance.InstanceId, sessionId, runtimeIdentifier, arguments);
            WorkerLaunchRequest request = payload.LaunchRequest;
            string stateDirectory = WorkerPersistentStateDirectory.Prepare(_catalog.WorkerStateRootPath, instance.InstanceId);
            using var cache = new CacheDirectoryAllocator(SessionRoot(instance)).Allocate(
                instance.InstanceId, sessionId, DateTimeOffset.UtcNow, TimeSpan.FromDays(1));
            request = new WorkerLaunchRequest(request.InstanceId, request.WorkerSessionId,
                request.ExecutablePath, request.WorkingDirectory, request.Arguments,
                new Dictionary<string, string>
                {
                    ["MP_FILE_CACHE_DIR"] = cache.Files.Path,
                    ["MP_TRANSFER_CACHE_DIR"] = cache.Transfers.Path,
                    ["MP_WORKER_STATE_DIR"] = stateDirectory,
                });
            int selectedVersion = 1;
            observation.Advance(WorkerSessionStage.CreatePipe);
            await using var pipe = SecureNamedPipeServerFactory.Create(new NamedPipeServerOptions(pipeName)
            {
                PipeOptions = PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
            });
            observation.Advance(WorkerSessionStage.CreateJob);
            using var job = WorkerJobObject.Create();
            observation.Advance(WorkerSessionStage.StartProcess);
            InstalledAdapter selected = topology.Installations.Single(item => item.InstallId == payload.InstallId);
            using WorkerProcessHandle worker = await WorkerProcessLauncher.StartInstalledAdapterAsync(
                selected, request, _catalog.PublisherTrust, cancellationToken).ConfigureAwait(false);
            bool jobAttached = false;
            try
            {
                observation.Advance(WorkerSessionStage.AttachJob);
                job.Attach(worker.Process);
                jobAttached = true;
                using var connectionTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                connectionTimeout.CancelAfter(TimeSpan.FromSeconds(15));
                observation.Advance(WorkerSessionStage.AwaitPipe);
                try
                {
                    await pipe.WaitForConnectionAsync(connectionTimeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (connectionTimeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                {
                    observation.DeadlineExpired = true;
                    throw;
                }
                observation.Advance(WorkerSessionStage.ValidatePeer);
                if (worker.Process.HasExited)
                {
                    throw new UnauthorizedAccessException("The launched Worker exited before its pipe handshake.");
                }
                NamedPipePeerIdentity.ValidateClient(pipe, worker.ProcessId, worker.Process.SessionId);
                await ServeWorkerAsync(pipe, topology, instance, sessionId, cache.Transfers.Path, worker.ProcessId, version => selectedVersion = version,
                    () => connected = true, observation, () => observation.Capture(sessionId, worker.Process, pipe),
                    cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                failureObservation = observation.Capture(sessionId, worker.Process, pipe);
                throw;
            }
            finally
            {
                if (failureObservation is null)
                {
                    observation.Advance(WorkerSessionStage.StopWorker);
                    failureObservation = observation.Capture(sessionId, worker.Process, pipe);
                }
                try
                {
                    if (pipe.IsConnected && !worker.Process.HasExited)
                    {
                        try
                        {
                            using var stopTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                            await WorkerControlFrames.WriteAsync(pipe, new ControlFrameEnvelope(selectedVersion, "Stop", Guid.NewGuid(),
                                instance.InstanceId, sessionId, false, JsonSerializer.SerializeToElement(new { })),
                                stopTimeout.Token).ConfigureAwait(false);
                            await worker.WaitForExitAsync(stopTimeout.Token).ConfigureAwait(false);
                        }
                        catch (Exception exception) when (exception is IOException or OperationCanceledException or
                            EndOfStreamException)
                        {
                            // The existing grace period ended; drain forced termination below.
                        }
                    }
                }
                finally
                {
                    // Closing a kill-on-close Job Object only requests termination. Retain the
                    // process reference until exit so private runtime mappings and file locks
                    // cannot outlive supervisor disposal or race package/cache reclamation.
                    if (jobAttached) job.Terminate();
                    else if (!worker.Process.HasExited)
                    {
                        try { worker.Process.Kill(entireProcessTree: true); }
                        catch (InvalidOperationException) when (worker.Process.HasExited) { }
                    }
                    // WaitForExitAsync may short-circuit through HasExited/GetExitCodeProcess
                    // before Windows signals completed termination. The mature synchronous
                    // wait uses that signal; await it without blocking the Host's control path.
                    await Task.Run(worker.Process.WaitForExit, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            await LogSessionFailureAsync(instance.InstanceId, exception,
                failureObservation ?? observation.Capture(sessionId)).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested) return false;
            await SetPhaseAsync(instance.InstanceId, "Worker failed", CancellationToken.None,
                exception.GetType().Name).ConfigureAwait(false);
            // Launch and protocol errors require intervention. An established pipe
            // that closes unexpectedly can reconnect after the old process has exited.
            return connected && exception is WorkerPipeDisconnectedException;
        }
        return false;
    }

    private async Task LogSessionFailureAsync(InstanceId instanceId, Exception exception, LogField[] observation)
    {
        if (_log is null) return;
        try
        {
            Exception cause = exception.GetBaseException();
            LogField[] nativeFailure = cause is System.ComponentModel.Win32Exception native
                ? [new("workerNativeErrorCode", native.NativeErrorCode.ToString(System.Globalization.CultureInfo.InvariantCulture))] : [];
            await _log.WriteAsync(new(LogLevel.Warning, "worker", "WorkerSessionFailed", DateTimeOffset.UtcNow,
                [new("instanceId", instanceId.ToString()),
                 new("failureCategory", SafeDiagnosticPolicy.ClassifyFailure(cause)),
                 new("workerFailureCode", cause is AdapterWorkerOperationException failure ? failure.FailureCode : "Unknown"),
                 new("hresult", cause.HResult.ToString("X8", System.Globalization.CultureInfo.InvariantCulture)),
                 .. nativeFailure,
                 .. observation]), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception loggingFailure) when (loggingFailure is not OperationCanceledException) { }
    }

    private async Task ServeWorkerAsync(
        NamedPipeServerStream pipe,
        MirrorPulseAdapterTopology topology,
        AdapterInstance instance,
        WorkerSessionId sessionId,
        string cacheDirectory,
        int processId,
        Action<int> selectProtocol,
        Action connected,
        WorkerSessionFailureObservation observation,
        Func<LogField[]> captureObservation,
        CancellationToken cancellationToken)
    {
        observation.Advance(WorkerSessionStage.AwaitHello);
        using var helloDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        helloDeadline.CancelAfter(TimeSpan.FromSeconds(5));
        ControlFrameEnvelope hello;
        try
        {
            hello = await WorkerControlFrames.ReadAsync(pipe, helloDeadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (helloDeadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            observation.DeadlineExpired = true;
            throw;
        }
        observation.Advance(WorkerSessionStage.Negotiate);
        ValidateFrame(hello, "Hello", instance.InstanceId, sessionId);
        InstalledAdapter installation = topology.Installations.Single(item => item.InstallId == instance.InstallId);
        AdapterWorkerProtocolSession protocol;
        try
        {
            protocol = AdapterWorkerProtocolSession.NegotiateDeployment(hello.Payload,
                topology.Roots.Where(root => root.InstanceId == instance.InstanceId), installation);
        }
        catch (InvalidDataException exception)
        {
            await WorkerControlFrames.WriteAsync(pipe, new ControlFrameEnvelope(1, "HandshakeRejected", hello.RequestId,
                instance.InstanceId, sessionId, true, JsonSerializer.SerializeToElement(new { code = exception.Message })),
                cancellationToken).ConfigureAwait(false);
            await LogSessionFailureAsync(instance.InstanceId, exception, captureObservation()).ConfigureAwait(false);
            await SetPhaseAsync(instance.InstanceId, "Worker error", cancellationToken, exception.Message).ConfigureAwait(false);
            return;
        }
        var channel = new AdapterWorkerReadRangeClient(pipe, instance.InstanceId, sessionId, protocol);
        selectProtocol(protocol.ProtocolVersion);
        var upload = new AdapterWorkerUploadClient(channel, instance.InstanceId, sessionId)
        {
            ReserveCache = (operation, length) => _budget.Reserve(instance.InstanceId, sessionId, operation, cacheDirectory, length)
        };
        var stat = new AdapterWorkerStatClient(channel, instance.InstanceId, sessionId);
        var update = new AdapterWorkerUpdateClient(channel, instance.InstanceId, sessionId, instance.InstallId);
        var directory = new AdapterWorkerDirectoryPageClient(channel, instance.InstanceId, sessionId);
        var mutations = new AdapterWorkerMutationClient(channel, instance.InstanceId, sessionId);
        var instanceOperations = new SemaphoreSlim(1, 1);
        observation.Advance(WorkerSessionStage.SendReady);
        await channel.WriteControlAsync(new ControlFrameEnvelope(1, "Ready", hello.RequestId,
            instance.InstanceId, sessionId, true, protocol.CreateReadyPayload(instance)),
            cancellationToken).ConfigureAwait(false);
        if (!_connected.TryAdd(instance.InstanceId, channel))
        {
            throw new InvalidOperationException("The Adapter instance already has a connected Worker.");
        }

        _uploads[instance.InstanceId] = upload;
        _stats[instance.InstanceId] = stat;
        _updateChecks[instance.InstanceId] = update;
        _directories[instance.InstanceId] = directory;
        _mutations[instance.InstanceId] = mutations;
        bool published = false;

        await using var remoteInbox = new AdapterWorkerRemoteBatchInbox((payload, token) =>
            (_remoteBatch ?? throw new InvalidDataException("The Host has no remote batch ingress configured."))
                (instance.InstanceId, payload, token), cancellationToken);
        cancellationToken = remoteInbox.CancellationToken;

        try
        {
            observation.Advance(WorkerSessionStage.ReceiveFrames);
            while (true)
            {
                ControlFrameEnvelope frame;
                try
                {
                    frame = await WorkerControlFrames.ReadAsync(pipe, cancellationToken).ConfigureAwait(false);
                }
                catch (IOException error) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new WorkerPipeDisconnectedException(error);
                }
                if (frame.ProtocolVersion != protocol.ProtocolVersion)
                    throw new InvalidDataException("The Worker changed its selected protocol version.");
                if (frame.IsResponse)
                {
                    if (channel.CanHandle(frame))
                    {
                        await channel.HandleResponseAsync(frame, cancellationToken).ConfigureAwait(false);
                    }
                    else if (upload.CanHandle(frame))
                    {
                        await upload.HandleResponseAsync(frame).ConfigureAwait(false);
                    }
                    else if (stat.CanHandle(frame))
                    {
                        await stat.HandleResponseAsync(frame).ConfigureAwait(false);
                    }
                    else if (directory.CanHandle(frame))
                    {
                        await directory.HandleResponseAsync(frame).ConfigureAwait(false);
                    }
                    else if (mutations.CanHandle(frame))
                    {
                        await mutations.HandleResponseAsync(frame).ConfigureAwait(false);
                    }
                    else if (!update.TryHandle(frame))
                    {
                        throw new AdapterWorkerOperationException("UncorrelatedResponse");
                    }
                    continue;
                }

                ValidateFrame(frame, null, instance.InstanceId, sessionId, protocol.ProtocolVersion);
                switch (frame.MessageType)
                {
                    case "CredentialRequest":
                        var response = await AdapterWorkerCredentialBroker.CreateResponseAsync(
                            _credentials, instance, frame, 1, cancellationToken).ConfigureAwait(false);
                        await channel.WriteControlAsync(response, cancellationToken)
                            .ConfigureAwait(false);
                        break;
                    case "HostKeyChallenge":
                        await channel.WriteControlAsync(new ControlFrameEnvelope(1, "HostKeyDecision", frame.RequestId,
                            instance.InstanceId, sessionId, true,
                            JsonSerializer.SerializeToElement(new
                            {
                                sha256 = frame.Payload.GetProperty("sha256").GetString(),
                                approved = false,
                            })), cancellationToken).ConfigureAwait(false);
                        break;
                    case "Connected":
                        if (published) throw new InvalidDataException("The Worker repeated its connection handshake.");
                        protocol.RecordConnectedCapabilities(frame.Payload);
                        _trials.TryGetValue(instance.InstanceId, out var trial);
                        if (trial is not null)
                        {
                            trial.Handshake.TrySetResult();
                            await trial.Commit.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                        }
                        var connection = new MirrorPulseWorkerConnection(installation.InstallId, installation.Version,
                            instance.ConfigurationRevision, sessionId)
                        {
                            ProcessId = processId,
                        };
                        _instanceOperations[instance.InstanceId] = instanceOperations;
                        _ready[instance.InstanceId] = new(channel, connection);
                        published = true;
                        connected();
                        trial?.Published.TrySetResult();
                        await SetPhaseAsync(instance.InstanceId, "Connected", cancellationToken).ConfigureAwait(false);
                        _workerConnected?.Invoke(instance.InstanceId);
                        break;
                    case AdapterDeploymentHealth.ReportMessage when protocol.Capabilities.Contains(
                        AdapterDeploymentContract.StructuredHealthCapability, StringComparer.Ordinal):
                        var issues = AdapterDeploymentHealth.ReadReport(installation.Manifest.Presentation!, frame.Payload);
                        _reportedHealth[instance.InstanceId] = new(instance.InstallId, instance.ConfigurationRevision, Array.AsReadOnly(issues));
                        break;
                    case "TransferProgress":
                        if (!published) throw new InvalidDataException("The Worker has not completed startup.");
                        await SaveTransferProgressAsync(instance.InstanceId, frame.Payload, cancellationToken)
                            .ConfigureAwait(false);
                        break;
                    case "RemoteBatch":
                        if (!published) throw new InvalidDataException("The Worker has not completed startup.");
                        if (_remoteBatch is null)
                        {
                            throw new InvalidDataException("The Host has no remote batch ingress configured.");
                        }

                        remoteInbox.Post(frame.Payload);
                        break;
                    case "Error":
                        var error = new AdapterWorkerOperationException(frame.Payload.TryGetProperty("code", out JsonElement value) &&
                            value.ValueKind == JsonValueKind.String ? value.GetString() : null);
                        await LogSessionFailureAsync(instance.InstanceId, error, captureObservation()).ConfigureAwait(false);
                        await SetPhaseAsync(instance.InstanceId, "Worker error", cancellationToken, error.FailureCode)
                            .ConfigureAwait(false);
                        return;
                    default:
                        throw new InvalidDataException("The Adapter sent an unexpected control message.");
                }
            }
        }
        finally
        {
            _ready.TryRemove(instance.InstanceId, out _);
            _connected.TryRemove(instance.InstanceId, out _);
            _uploads.TryRemove(instance.InstanceId, out _);
            _stats.TryRemove(instance.InstanceId, out _);
            _updateChecks.TryRemove(instance.InstanceId, out _);
            _directories.TryRemove(instance.InstanceId, out _);
            _mutations.TryRemove(instance.InstanceId, out _);
            _instanceOperations.TryRemove(instance.InstanceId, out _);
            channel.Close();
            upload.Close();
            stat.Close();
            update.Close();
            directory.Close();
            mutations.Close();
            // RPCs already holding or waiting on this managed-only gate can still unwind.
            // Removing the gate from the session lookup lets those callers drain it safely.
        }
    }

    private Task SetPhaseAsync(
        InstanceId instanceId,
        string phase,
        CancellationToken cancellationToken,
        string? errorCode = null) =>
        _catalog.SaveInstanceRuntimeStateAsync(new(instanceId, phase, false, null, errorCode), cancellationToken);

    private async Task SaveTransferProgressAsync(
        InstanceId instanceId,
        JsonElement payload,
        CancellationToken cancellationToken)
    {
        string operation = payload.GetProperty("operation").GetString()
            ?? throw new InvalidDataException("The transfer progress operation is missing.");
        long bytesTransferred = payload.GetProperty("bytesTransferred").GetInt64();
        long? totalBytes = payload.TryGetProperty("totalBytes", out JsonElement total)
            && total.ValueKind is not JsonValueKind.Null
            ? total.GetInt64()
            : null;
        if (string.IsNullOrWhiteSpace(operation) || bytesTransferred < 0 ||
            (totalBytes is not null && totalBytes.Value < 0) ||
            (totalBytes is not null && bytesTransferred > totalBytes.Value))
        {
            throw new InvalidDataException("The transfer progress values are invalid.");
        }

        string phase = payload.TryGetProperty("phase", out JsonElement phaseElement) &&
            phaseElement.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(phaseElement.GetString())
            ? phaseElement.GetString()!
            : "Transferring";
        MirrorPulseInstanceRuntimeState? current = await _catalog
            .ReadInstanceRuntimeStateAsync(instanceId, cancellationToken).ConfigureAwait(false);
        await _catalog.SaveInstanceRuntimeStateAsync(new(
            instanceId,
            phase,
            current?.RequiresFullRescan ?? false,
            current?.LastSuccessfulSync,
            current?.LastErrorCode,
            new MirrorPulseTransferProgress(operation, bytesTransferred, totalBytes, DateTimeOffset.UtcNow)),
            cancellationToken).ConfigureAwait(false);
    }

    internal static void ValidateFrame(
        ControlFrameEnvelope frame,
        string? expectedMessage,
        InstanceId instanceId,
        WorkerSessionId sessionId,
        int protocolVersion = 1)
    {
        if (frame.ProtocolVersion != protocolVersion || frame.InstanceId != instanceId || frame.WorkerSessionId != sessionId ||
            frame.IsResponse || (expectedMessage is not null && frame.MessageType != expectedMessage))
        {
            throw new InvalidDataException("The Adapter control frame does not belong to this session.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _shutdown.CancelAsync().ConfigureAwait(false);
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(_workers.Values.Select(run => run.Completion)).ConfigureAwait(false);
        }
        finally
        {
            foreach (var run in _workers.Values) run.Stop.Dispose();
            _workers.Clear();
            _shutdown.Dispose();
            _log?.Dispose();
            _lifecycle.Release();
        }
    }

    private sealed record ReadyWorker(AdapterWorkerReadRangeClient Channel, MirrorPulseWorkerConnection Connection);

    private sealed class WorkerPipeDisconnectedException(IOException cause) : IOException("The Worker pipe disconnected.", cause);

    private sealed record DeploymentHealthSnapshot(InstallId InstallId, Guid? ConfigurationRevision,
        IReadOnlyList<AdapterHealthIssue> Issues);
}
