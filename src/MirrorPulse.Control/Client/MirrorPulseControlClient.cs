using System.Text.Json;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Control.Transport;
using MirrorPulse.Core.Conflicts;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.Transport;

namespace MirrorPulse.Control.Client;

/// <summary>
/// Options for a current-user control client.
/// </summary>
public sealed record MirrorPulseControlClientOptions
{
    public string? PipeName { get; init; }

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(2);

    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public int? ExpectedHostProcessId { get; init; }
    public Func<string>? GetExpectedHostExecutablePath { get; init; }

    /// <summary>
    /// Starts the current-user Host after an initial connection failure.
    /// </summary>
    public Func<CancellationToken, Task>? EnsureHostStartedAsync { get; init; }

    internal void Validate()
    {
        if (ConnectTimeout < TimeSpan.Zero || RequestTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(RequestTimeout),
                "Control client timeouts must be positive.");
        }
    }
}

/// <summary>
/// A structured failure returned by the control client.
/// </summary>
public sealed class MirrorPulseControlException : Exception
{
    public MirrorPulseControlException(ControlError error, Guid? requestId = null)
        : base(error?.Message ?? throw new ArgumentNullException(nameof(error)))
    {
        Error = error;
        RequestId = requestId;
    }

    public ControlError Error { get; }

    public Guid? RequestId { get; }
}

/// <summary>
/// Sends typed requests to the current-user Host control pipe.
/// </summary>
public sealed class MirrorPulseControlClient
{
    public Task<MirrorPulseControlNamespaceInitialization> InitializeNamespaceProtectionAsync(Guid operationId,
        CancellationToken cancellationToken = default) => SendAsync<NamespaceProtectionInitializeArguments, MirrorPulseControlNamespaceInitialization>(
            MirrorPulseControlCommands.NamespaceProtectionInitialize, new(operationId), cancellationToken);

    public Task<MirrorPulseControlNamespaceInitialization> GetNamespaceInitializationStatusAsync(Guid operationId,
        CancellationToken cancellationToken = default) => SendAsync<NamespaceProtectionInitializationStatusArguments, MirrorPulseControlNamespaceInitialization>(
            MirrorPulseControlCommands.NamespaceProtectionInitializationStatus, new(operationId), cancellationToken);

    public Task<MirrorPulseControlNamespaceInitialization> RecoverNamespaceCurrentTreeAsync(Guid operationId,
        CancellationToken cancellationToken = default) => SendAsync<NamespaceProtectionRecoverCurrentArguments, MirrorPulseControlNamespaceInitialization>(
            MirrorPulseControlCommands.NamespaceProtectionRecoverCurrent, new(operationId), cancellationToken);

    public Task<MirrorPulseControlNamespaceInitialization> RecoverNamespaceRootAsync(Guid operationId, Guid rootId,
        CancellationToken cancellationToken = default) => SendAsync<NamespaceProtectionRecoverRootArguments, MirrorPulseControlNamespaceInitialization>(
            MirrorPulseControlCommands.NamespaceProtectionRecoverRoot, new(operationId, rootId), cancellationToken);

    public Task<IReadOnlyList<MirrorPulseControlNamespaceInitialization>> GetNamespaceInitializationsAsync(
        Guid? afterOperationId = null, int limit = 256, CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceProtectionInitializationsArguments, IReadOnlyList<MirrorPulseControlNamespaceInitialization>>(
            MirrorPulseControlCommands.NamespaceProtectionInitializations, new(afterOperationId, limit), cancellationToken);

    public Task<IReadOnlyList<MirrorPulseControlPermissionCapture>> GetNamespacePermissionCapturesAsync(Guid rootId,
        Guid? afterManifestId = null, int limit = 256, CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceProtectionCapturesArguments, IReadOnlyList<MirrorPulseControlPermissionCapture>>(
            MirrorPulseControlCommands.NamespaceProtectionCaptures, new(rootId, afterManifestId, limit), cancellationToken);

    public Task<MirrorPulseControlOriginalTreeRecovery> RecoverNamespaceOriginalTreeAsync(Guid manifestId,
        CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceProtectionRecoverTreeArguments, MirrorPulseControlOriginalTreeRecovery>(
            MirrorPulseControlCommands.NamespaceProtectionRecoverTree, new(manifestId), cancellationToken);

    private readonly MirrorPulseControlClientOptions _options;

    /// <summary>Waits within the existing request budget while lifecycle queries and stop remain available.</summary>
    /// <remarks>A timeout leaves the Host's initialization and durable recovery ownership intact.</remarks>
    public Task<MirrorPulseHostStatus> WaitForHostReadyAsync(CancellationToken cancellationToken = default) =>
        WaitForHostReadyAsync(static () => null, cancellationToken);

    internal async Task<MirrorPulseHostStatus> WaitForHostReadyAsync(Func<int?> launchedExitCode, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(_options.RequestTimeout);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            while (true)
            {
                stop.Token.ThrowIfCancellationRequested();
                if (launchedExitCode() is int exitCode)
                    throw new MirrorPulseControlException(MirrorPulseHostStartupCoordinator.StartupExit(exitCode));
                MirrorPulseHostStatus status;
                try { status = await GetHostStatusAsync(stop.Token).ConfigureAwait(false); }
                catch (MirrorPulseControlException error) when (error.Error is
                { Code: MirrorPulseControlErrorCodes.HostBusy or MirrorPulseControlErrorCodes.HostUnavailable, Retryable: true })
                {
                    // Concurrent cold starts can occupy every reserved status slot.
                    // Retry only this observation, within the original readiness deadline.
                    await Task.Delay(TimeSpan.FromMilliseconds(100), stop.Token).ConfigureAwait(false);
                    continue;
                }
                if (status.State is "Running" or "Degraded") return status;
                if (status.State is not ("Created" or "Starting"))
                    throw new MirrorPulseControlException(new ControlError(MirrorPulseControlErrorCodes.HostStartFailed,
                        "The Host stopped or failed during initialization.", MirrorPulse.Core.Contracts.ErrorCategory.Native, retryable: true));
                await Task.Delay(TimeSpan.FromMilliseconds(100), stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw new MirrorPulseControlException(new ControlError(MirrorPulseControlErrorCodes.RequestTimeout,
                "The Host has not completed initialization within the request timeout. Its lifecycle status remains available.",
                MirrorPulse.Core.Contracts.ErrorCategory.Network, retryable: true));
        }
    }
    private readonly string _pipeName;

    public MirrorPulseControlClient(MirrorPulseControlClientOptions? options = null)
    {
        _options = options ?? new MirrorPulseControlClientOptions();
        _options.Validate();
        _pipeName = string.IsNullOrWhiteSpace(_options.PipeName)
            ? MirrorPulseControlPipeNames.CurrentUserV1()
            : _options.PipeName.Trim();
    }

    public string PipeName => _pipeName;

    public async Task<ControlResponseEnvelope> SendEnvelopeAsync<TArguments>(
        string command,
        TArguments arguments,
        CancellationToken cancellationToken = default)
        where TArguments : IMirrorPulseControlArguments
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            throw new ArgumentException("A control command is required.", nameof(command));
        }

        ArgumentNullException.ThrowIfNull(arguments);
        TimeSpan requestTimeout = command == MirrorPulseControlCommands.InstanceInstallUpdate &&
            _options.RequestTimeout < TimeSpan.FromMinutes(2) ? TimeSpan.FromMinutes(2) : _options.RequestTimeout;
        using var timeout = new CancellationTokenSource(requestTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, timeout.Token);
        try
        {
            using var argumentsDocument = JsonDocument.Parse(
                MirrorPulseControlJsonCodec.Serialize(arguments));
            var request = new ControlRequestEnvelope(
                MirrorPulseControlSchema.CurrentVersion,
                Guid.NewGuid(),
                command,
                argumentsDocument.RootElement,
                typeof(MirrorPulseControlClient).Assembly.GetName().Version?.ToString());

            await using var pipe = await ConnectAsync(linked.Token).ConfigureAwait(false);
            NamedPipePeerIdentity.ValidateServer(pipe, _options.ExpectedHostProcessId);
            if (_options.GetExpectedHostExecutablePath is not null)
            {
                NamedPipePeerIdentity.ValidateServerImage(pipe, _options.GetExpectedHostExecutablePath());
            }
            await MirrorPulseControlPipeTransport.WriteFrameAsync(
                pipe,
                MirrorPulseControlJsonCodec.Serialize(request),
                linked.Token).ConfigureAwait(false);
            var response = MirrorPulseControlJsonCodec.Deserialize<ControlResponseEnvelope>(
                await MirrorPulseControlPipeTransport.ReadFrameAsync(pipe, linked.Token)
                    .ConfigureAwait(false));
            if (response.RequestId != request.RequestId)
            {
                throw new MirrorPulseControlException(
                    new ControlError(
                        MirrorPulseControlErrorCodes.InvalidRequest,
                        "The Host returned a response for a different request.",
                        MirrorPulse.Core.Contracts.ErrorCategory.Protocol),
                    request.RequestId);
            }

            if (!response.Succeeded)
            {
                throw new MirrorPulseControlException(MirrorPulseControlErrorCodes.ForClient(response.Error!), request.RequestId);
            }

            return response;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw new MirrorPulseControlException(
                new ControlError(
                    MirrorPulseControlErrorCodes.RequestTimeout,
                    "The control request timed out.",
                    MirrorPulse.Core.Contracts.ErrorCategory.Network,
                    retryable: true));
        }
        catch (InvalidDataException)
        {
            throw new MirrorPulseControlException(
                new ControlError(
                    MirrorPulseControlErrorCodes.InvalidRequest,
                    "The Host returned an invalid control response.",
                    MirrorPulse.Core.Contracts.ErrorCategory.Protocol));
        }
        catch (UnauthorizedAccessException)
        {
            throw new MirrorPulseControlException(new ControlError(MirrorPulseControlErrorCodes.Unauthorized,
                "The control pipe peer identity could not be verified.", MirrorPulse.Core.Contracts.ErrorCategory.Authorization));
        }
        catch (Exception exception) when (exception is EndOfStreamException or IOException)
        {
            throw new MirrorPulseControlException(
                new ControlError(
                    MirrorPulseControlErrorCodes.HostUnavailable,
                    "The MirrorPulse Host disconnected before completing the request.",
                    MirrorPulse.Core.Contracts.ErrorCategory.Network,
                    retryable: true));
        }
    }

    public async Task<TResponse> SendAsync<TArguments, TResponse>(
        string command,
        TArguments arguments,
        CancellationToken cancellationToken = default)
        where TArguments : IMirrorPulseControlArguments
    {
        var response = await SendEnvelopeAsync(command, arguments, cancellationToken)
            .ConfigureAwait(false);
        if (response.Data is not { } data)
        {
            throw new MirrorPulseControlException(
                new ControlError(
                    MirrorPulseControlErrorCodes.InvalidRequest,
                    "The Host returned no result data.",
                    MirrorPulse.Core.Contracts.ErrorCategory.Protocol),
                response.RequestId);
        }

        return MirrorPulseControlJsonCodec.Deserialize<TResponse>(
            System.Text.Encoding.UTF8.GetBytes(data.GetRawText()));
    }

    public Task<ControlBlockedPage> GetBlockedOperationsAsync(BlockedPageArguments request,
        CancellationToken token = default) =>
        SendAsync<BlockedPageArguments, ControlBlockedPage>(
            MirrorPulseControlCommands.SyncBlocked, request, token);

    public Task<MirrorPulseAppStatusResponse> GetStatusAsync(CancellationToken cancellationToken = default) =>
        SendAsync<ControlEmptyArguments, MirrorPulseAppStatusResponse>(
            MirrorPulseControlCommands.SyncStatus, new(), cancellationToken);

    public Task<MirrorPulseAppStatusResponse> RefreshAsync(
        bool force = false,
        CancellationToken cancellationToken = default) =>
        SendAsync<SyncRefreshArguments, MirrorPulseAppStatusResponse>(
            MirrorPulseControlCommands.SyncRefresh, new(force), cancellationToken);

    public Task<MirrorPulseHostStatus> GetHostStatusAsync(
        CancellationToken cancellationToken = default) =>
        SendAsync<ControlEmptyArguments, MirrorPulseHostStatus>(
            MirrorPulseControlCommands.HostStatus, new(), cancellationToken);

    public Task<MirrorPulseHostStatus> StartHostAsync(
        bool force = false,
        CancellationToken cancellationToken = default) =>
        SendAsync<HostLifecycleArguments, MirrorPulseHostStatus>(
            MirrorPulseControlCommands.HostStart, new(force), cancellationToken);

    public Task<MirrorPulseHostStatus> StopHostAsync(
        bool force = false,
        CancellationToken cancellationToken = default) =>
        SendAsync<HostLifecycleArguments, MirrorPulseHostStatus>(
            MirrorPulseControlCommands.HostStop, new(force), cancellationToken);

    public Task<MirrorPulseHostStatus> RestartHostAsync(
        bool force = false,
        CancellationToken cancellationToken = default) =>
        SendAsync<HostLifecycleArguments, MirrorPulseHostStatus>(
            MirrorPulseControlCommands.HostRestart, new(force), cancellationToken);

    public Task<MirrorPulseControlTopology> GetAdapterTopologyAsync(
        CancellationToken cancellationToken = default) =>
        SendAsync<ControlEmptyArguments, MirrorPulseControlTopology>(
            MirrorPulseControlCommands.AdapterList, new(), cancellationToken);

    public Task<MirrorPulseControlTopology> GetInstancesAsync(
        int? limit = null,
        string? cursor = null,
        CancellationToken cancellationToken = default) =>
        SendAsync<InstanceListArguments, MirrorPulseControlTopology>(
            MirrorPulseControlCommands.InstanceList,
            new(limit, cursor), cancellationToken);

    public Task<IReadOnlyList<MirrorPulseControlRootStatus>> GetRootsAsync(CancellationToken cancellationToken = default) =>
        SendAsync<ControlEmptyArguments, IReadOnlyList<MirrorPulseControlRootStatus>>(
            MirrorPulseControlCommands.RootList, new(), cancellationToken);

    public Task<MirrorPulseControlRootRecovery> RecoverRootRenameAsync(Guid operationId,
        CancellationToken cancellationToken = default) =>
        SendAsync<RootRecoverArguments, MirrorPulseControlRootRecovery>(
            MirrorPulseControlCommands.RootRecover, new(operationId), cancellationToken);

    public Task<MirrorPulseControlRootRenamePreparation> PrepareRootRenameAsync(Guid rootId, string label,
        CancellationToken cancellationToken = default) =>
        SendAsync<RootPrepareRenameArguments, MirrorPulseControlRootRenamePreparation>(
            MirrorPulseControlCommands.RootPrepareRename, new(rootId, label), cancellationToken);

    public Task<MirrorPulseControlRootExecution> ExecuteRootRenameAsync(Guid operationId,
        CancellationToken cancellationToken = default) =>
        SendAsync<RootExecuteRenameArguments, MirrorPulseControlRootExecution>(
            MirrorPulseControlCommands.RootExecuteRename, new(operationId), cancellationToken);

    public Task<MirrorPulseControlRootCancellation> CancelRootRenameAsync(Guid operationId,
        CancellationToken cancellationToken = default) =>
        SendAsync<RootCancelRenameArguments, MirrorPulseControlRootCancellation>(
            MirrorPulseControlCommands.RootCancelRename, new(operationId), cancellationToken);

    public Task<MirrorPulseControlNamespaceMemberCreation> CreateNamespaceMemberAsync(Guid operationId, Guid parentMemberId,
        string name, bool isDirectory = false, CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceMemberCreateArguments, MirrorPulseControlNamespaceMemberCreation>(
            MirrorPulseControlCommands.NamespaceMemberCreate, new(operationId, parentMemberId, name, isDirectory), cancellationToken);

    public Task<MirrorPulseControlNamespaceImportPreparation> PrepareNamespaceImportAsync(Guid operationId, Guid parentMemberId,
        string name, string sourcePath, CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceMemberPrepareImportArguments, MirrorPulseControlNamespaceImportPreparation>(
            MirrorPulseControlCommands.NamespaceMemberPrepareImport, new(operationId, parentMemberId, name, sourcePath), cancellationToken);

    public Task<MirrorPulseControlNamespaceMemberCreation> ExecuteNamespaceImportAsync(Guid operationId,
        CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceMemberImportArguments, MirrorPulseControlNamespaceMemberCreation>(
            MirrorPulseControlCommands.NamespaceMemberImport, new(operationId), cancellationToken);

    public Task<MirrorPulseControlNamespaceImportStatus> GetNamespaceImportStatusAsync(Guid operationId,
        CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceMemberImportStatusArguments, MirrorPulseControlNamespaceImportStatus>(
            MirrorPulseControlCommands.NamespaceMemberImportStatus, new(operationId), cancellationToken);

    public Task<MirrorPulseControlNamespaceReplacementPreparation> PrepareNamespaceReplacementAsync(Guid operationId, Guid memberId,
        string sourcePath, CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceMemberPrepareReplaceArguments, MirrorPulseControlNamespaceReplacementPreparation>(
            MirrorPulseControlCommands.NamespaceMemberPrepareReplace, new(operationId, memberId, sourcePath), cancellationToken);

    public Task<MirrorPulseControlNamespaceReplacementCompletion> ExecuteNamespaceReplacementAsync(Guid operationId,
        CancellationToken cancellationToken = default) => SendAsync<NamespaceMemberReplaceArguments, MirrorPulseControlNamespaceReplacementCompletion>(
            MirrorPulseControlCommands.NamespaceMemberReplace, new(operationId), cancellationToken);

    public Task<MirrorPulseControlNamespaceReplacementStatus> GetNamespaceReplacementStatusAsync(Guid operationId,
        CancellationToken cancellationToken = default) => SendAsync<NamespaceMemberReplacementStatusArguments, MirrorPulseControlNamespaceReplacementStatus>(
            MirrorPulseControlCommands.NamespaceMemberReplacementStatus, new(operationId), cancellationToken);

    public Task<MirrorPulseControlNamespaceMemberInspection> InspectNamespaceMemberAsync(string relativePath, bool isDirectory = false,
        CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceMemberInspectArguments, MirrorPulseControlNamespaceMemberInspection>(
            MirrorPulseControlCommands.NamespaceMemberInspect, new(relativePath, isDirectory), cancellationToken);

    public Task<MirrorPulseControlNamespaceMemberMovePreparation> PrepareNamespaceMemberMoveAsync(Guid operationId, Guid memberId,
        Guid targetParentMemberId, string targetName, CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceMemberPrepareMoveArguments, MirrorPulseControlNamespaceMemberMovePreparation>(
            MirrorPulseControlCommands.NamespaceMemberPrepareMove, new(operationId, memberId, targetParentMemberId, targetName), cancellationToken);

    public Task<IReadOnlyList<MirrorPulseControlNamespaceMemberTreeEntry>> GetNamespaceMemberTreeAsync(Guid memberId,
        CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceMemberTreeArguments, IReadOnlyList<MirrorPulseControlNamespaceMemberTreeEntry>>(
            MirrorPulseControlCommands.NamespaceMemberTree, new(memberId), cancellationToken);

    public Task<MirrorPulseControlNamespaceMemberMoveResult> ExecuteNamespaceMemberMoveAsync(Guid operationId,
        CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceMemberMoveArguments, MirrorPulseControlNamespaceMemberMoveResult>(
            MirrorPulseControlCommands.NamespaceMemberMove, new(operationId), cancellationToken);

    public Task<MirrorPulseControlNamespaceMemberMoveStatus> GetNamespaceMemberMoveStatusAsync(Guid operationId,
        CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceMemberMoveStatusArguments, MirrorPulseControlNamespaceMemberMoveStatus>(
            MirrorPulseControlCommands.NamespaceMemberMoveStatus, new(operationId), cancellationToken);

    public Task<MirrorPulseControlNamespaceMemberRetirementPreparation> PrepareNamespaceMemberRetirementAsync(Guid operationId,
        Guid memberId, CancellationToken cancellationToken = default) =>
        PrepareNamespaceMemberRetirementAsync(operationId, memberId, false, cancellationToken);

    public Task<MirrorPulseControlNamespaceMemberRetirementPreparation> PrepareNamespaceMemberRetirementAsync(Guid operationId,
        Guid memberId, bool recursive, CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceMemberPrepareRetirementArguments, MirrorPulseControlNamespaceMemberRetirementPreparation>(
            MirrorPulseControlCommands.NamespaceMemberPrepareRetirement, new(operationId, memberId, recursive), cancellationToken);

    public Task<MirrorPulseControlNamespaceMemberRetirementResult> ExecuteNamespaceMemberRetirementAsync(Guid operationId,
        CancellationToken cancellationToken = default) =>
        ExecuteNamespaceMemberRetirementAsync(operationId, false, cancellationToken);

    public Task<MirrorPulseControlNamespaceMemberRetirementResult> ExecuteNamespaceMemberRetirementAsync(Guid operationId,
        bool recursive, CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceMemberRetirementArguments, MirrorPulseControlNamespaceMemberRetirementResult>(
            MirrorPulseControlCommands.NamespaceMemberRetirement, new(operationId, recursive), cancellationToken);

    public Task<MirrorPulseControlNamespaceMemberRetirementResult> GetNamespaceMemberRetirementAsync(Guid operationId,
        CancellationToken cancellationToken = default) =>
        GetNamespaceMemberRetirementAsync(operationId, false, cancellationToken);

    public Task<MirrorPulseControlNamespaceMemberRetirementResult> GetNamespaceMemberRetirementAsync(Guid operationId,
        bool recursive, CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceMemberRetirementStatusArguments, MirrorPulseControlNamespaceMemberRetirementResult>(
            MirrorPulseControlCommands.NamespaceMemberRetirementStatus, new(operationId, recursive), cancellationToken);

    public Task<MirrorPulseControlRemoteRetirementStatus> GetNamespaceRemoteRetirementStatusAsync(Guid operationId,
        CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceRemoteRetirementStatusArguments, MirrorPulseControlRemoteRetirementStatus>(
            MirrorPulseControlCommands.NamespaceRemoteRetirementStatus, new(operationId), cancellationToken);

    public Task<MirrorPulseControlRemoteRetirementPage> GetNamespaceRemoteRetirementsAsync(Guid rootId,
        Guid? afterOperationId = null, int limit = 64, CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceRemoteRetirementsArguments, MirrorPulseControlRemoteRetirementPage>(
            MirrorPulseControlCommands.NamespaceRemoteRetirements, new(rootId, afterOperationId, limit), cancellationToken);

    public Task<MirrorPulseControlRemoteDeleteStatus> GetNamespaceRemoteDeleteStatusAsync(Guid commandId,
        CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceRemoteDeleteStatusArguments, MirrorPulseControlRemoteDeleteStatus>(
            MirrorPulseControlCommands.NamespaceRemoteDeleteStatus, new(commandId), cancellationToken);

    public Task<MirrorPulseControlRemoteUpdateStatus> GetNamespaceRemoteUpdateStatusAsync(Guid operationId,
        CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceRemoteUpdateStatusArguments, MirrorPulseControlRemoteUpdateStatus>(
            MirrorPulseControlCommands.NamespaceRemoteUpdateStatus, new(operationId), cancellationToken);

    public Task<MirrorPulseControlTransferStatus> GetNamespaceTransferStatusAsync(Guid operationId,
        CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceTransferStatusArguments, MirrorPulseControlTransferStatus>(
            MirrorPulseControlCommands.NamespaceTransferStatus, new(operationId), cancellationToken);

    public Task<MirrorPulseControlTransfers> GetNamespaceTransfersAsync(Guid rootId,
        CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceTransfersArguments, MirrorPulseControlTransfers>(
            MirrorPulseControlCommands.NamespaceTransfers, new(rootId), cancellationToken);

    public Task<MirrorPulseControlTransferStatus> PrepareNamespaceTransferAsync(Guid operationId, Guid sourceMemberId,
        Guid targetParentMemberId, string targetName, CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceTransferPrepareArguments, MirrorPulseControlTransferStatus>(MirrorPulseControlCommands.NamespaceTransferPrepare,
            new(operationId, sourceMemberId, targetParentMemberId, targetName), cancellationToken);

    public Task<MirrorPulseControlTransferStatus> MoveNamespaceTransferAsync(Guid operationId, Guid sourceMemberId,
        Guid targetParentMemberId, string targetName, CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceTransferMoveArguments, MirrorPulseControlTransferStatus>(MirrorPulseControlCommands.NamespaceTransferMove,
            new(operationId, sourceMemberId, targetParentMemberId, targetName), cancellationToken);

    public Task<MirrorPulseControlTransferStatus> ResumeNamespaceTransferAsync(Guid operationId,
        CancellationToken cancellationToken = default) => SendAsync<NamespaceTransferResumeArguments, MirrorPulseControlTransferStatus>(
            MirrorPulseControlCommands.NamespaceTransferResume, new(operationId), cancellationToken);

    public Task<MirrorPulseControlRemoteUpdates> GetNamespaceRemoteUpdatesAsync(Guid rootId,
        CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceRemoteUpdatesArguments, MirrorPulseControlRemoteUpdates>(
            MirrorPulseControlCommands.NamespaceRemoteUpdates, new(rootId), cancellationToken);

    public Task<MirrorPulseControlRemoteUpdateStatus> RecoverNamespaceRemoteUpdateAsync(Guid operationId,
        CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceRemoteUpdateRecoverArguments, MirrorPulseControlRemoteUpdateStatus>(
            MirrorPulseControlCommands.NamespaceRemoteUpdateRecover, new(operationId), cancellationToken);

    public Task<MirrorPulseControlRemoteDeletePage> GetNamespaceRemoteDeletesAsync(Guid rootId, Guid? afterCommandId = null,
        int limit = 64, CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceRemoteDeletesArguments, MirrorPulseControlRemoteDeletePage>(
            MirrorPulseControlCommands.NamespaceRemoteDeletes, new(rootId, afterCommandId, limit), cancellationToken);

    public Task<MirrorPulseControlRemoteDeleteStatus> RecoverNamespaceRemoteDeleteAsync(Guid commandId,
        CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceRemoteDeleteRecoverArguments, MirrorPulseControlRemoteDeleteStatus>(
            MirrorPulseControlCommands.NamespaceRemoteDeleteRecover, new(commandId), cancellationToken);

    public Task<MirrorPulseControlNamespaceBirthRecoveryResult> ExecuteNamespaceBirthRecoveryAsync(Guid recoveryId,
        CancellationToken cancellationToken = default) =>
        SendAsync<NamespaceBirthRecoverArguments, MirrorPulseControlNamespaceBirthRecoveryResult>(
            MirrorPulseControlCommands.NamespaceBirthRecover, new(recoveryId), cancellationToken);

    public Task<MirrorPulseControlConflictList> QueryConflictsAsync(ConflictListArguments arguments, CancellationToken cancellationToken = default) =>
        SendAsync<ConflictListArguments, MirrorPulseControlConflictList>(MirrorPulseControlCommands.ConflictList, arguments, cancellationToken);

    public Task<MirrorPulseControlConflictList> GetConflictAsync(Guid conflictId, CancellationToken cancellationToken = default) =>
        SendAsync<ConflictListArguments, MirrorPulseControlConflictList>(
            MirrorPulseControlCommands.ConflictList, new(1, null, conflictId), cancellationToken);

    public Task<MirrorPulseControlConflictList> GetConflictsAsync(
        int? limit = null,
        string? cursor = null,
        CancellationToken cancellationToken = default) =>
        SendAsync<ConflictListArguments, MirrorPulseControlConflictList>(
            MirrorPulseControlCommands.ConflictList, new(limit, cursor), cancellationToken);

    public async Task<MirrorPulseControlOperation> StartOperationAsync(
        OperationStartArguments request, CancellationToken token = default)
    {
        var receipt = await SendAsync<OperationStartArguments, MirrorPulseControlOperation>(
            MirrorPulseControlCommands.OperationStart, request, token).ConfigureAwait(false);
        if (!Guid.TryParse(receipt.OperationId, out Guid id) || id != request.OperationId || receipt.Action != request.Action)
            throw new InvalidDataException("The Host returned a different operation.");
        return receipt;
    }

    /// <summary>Wait for the admitted command without submitting a second mutation.</summary>
    public async Task<MirrorPulseControlOperation> WaitForOperationAsync(MirrorPulseControlOperation receipt,
        Action<MirrorPulseControlOperation>? progress = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        if (!Guid.TryParse(receipt.OperationId, out var id) || id == Guid.Empty)
            throw new InvalidDataException("Missing operation ID.");
        if (receipt.Terminal) return receipt;
        await foreach (var item in ObserveOperationAsync(id, token: token))
        {
            if (item.Action != receipt.Action || item.TargetId != receipt.TargetId)
                throw new InvalidDataException("The operation changed during observation.");
            progress?.Invoke(item);
            if (item.Terminal) return item;
        }
        throw new InvalidDataException("The Host did not return a terminal result.");
    }

    public Task<MirrorPulseControlOperation> GetOperationAsync(
        string operationId, CancellationToken cancellationToken = default) =>
        SendAsync<OperationIdArguments, MirrorPulseControlOperation>(
            MirrorPulseControlCommands.OperationGet, new(operationId), cancellationToken);

    public Task<MirrorPulseControlOperation> WatchOperationAsync(
        string operationId, CancellationToken cancellationToken = default) =>
        SendAsync<OperationIdArguments, MirrorPulseControlOperation>(
            MirrorPulseControlCommands.OperationWatch, new(operationId), cancellationToken);

    public async IAsyncEnumerable<MirrorPulseControlOperation> ObserveOperationAsync(
        Guid id, long after = 0,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token = default)
    {
        if (id == Guid.Empty || after < 0) throw new ArgumentException("Invalid operation identity or cursor.");
        int failures = 0;
        while (true)
        {
            MirrorPulseControlOperation update;
            try
            {
                update = await SendAsync<OperationIdArguments, MirrorPulseControlOperation>(
                    MirrorPulseControlCommands.OperationWatch, new(id.ToString("D"), after), token).ConfigureAwait(false);
                failures = 0;
            }
            catch (MirrorPulseControlException error) when (error.Error.Retryable &&
                error.Error.Code is MirrorPulseControlErrorCodes.HostUnavailable or MirrorPulseControlErrorCodes.HostBusy
                    or MirrorPulseControlErrorCodes.RequestTimeout)
            {
                if (++failures > 12) throw;
                await Task.Delay(Math.Min(failures * 200, 2000), token).ConfigureAwait(false);
                continue;
            }

            if (!Guid.TryParse(update.OperationId, out Guid returned) || returned != id ||
                string.IsNullOrWhiteSpace(update.State) || update.Cursor is not { } cursor ||
                cursor <= 0 || cursor < after || (cursor - after > 1) != update.Reset)
                throw new InvalidDataException("The operation stream is inconsistent.");

            if (cursor == after)
            {
                if (update.Terminal) yield break;
                await Task.Delay(300, token).ConfigureAwait(false);
                continue;
            }
            after = cursor;
            yield return update;
            if (update.Terminal) yield break;
        }
    }

    public Task<MirrorPulseControlOperation> CancelOperationAsync(
        string operationId, CancellationToken cancellationToken = default) =>
        SendAsync<OperationIdArguments, MirrorPulseControlOperation>(
            MirrorPulseControlCommands.OperationCancel, new(operationId), cancellationToken);

    public Task<MirrorPulseControlSettings> GetSettingsAsync(
        CancellationToken cancellationToken = default) =>
        SendAsync<ControlEmptyArguments, MirrorPulseControlSettings>(
            MirrorPulseControlCommands.SettingsGet, new(), cancellationToken);

    public Task<MirrorPulseControlSettings> SetSettingsAsync(
        MirrorPulseSettingsUpdateArguments arguments,
        CancellationToken cancellationToken = default) =>
        SendAsync<MirrorPulseSettingsUpdateArguments, MirrorPulseControlSettings>(
            MirrorPulseControlCommands.SettingsSet, arguments, cancellationToken);

    public Task<DiagnosticsPreview> PreviewDiagnosticsAsync(DiagnosticsPreviewArguments arguments,
        CancellationToken cancellationToken = default) =>
        SendAsync<DiagnosticsPreviewArguments, DiagnosticsPreview>(
            MirrorPulseControlCommands.DiagnosticsPreview, arguments, cancellationToken);

    public Task<MirrorPulseControlDiagnosticsResult> CollectDiagnosticsAsync(
        DiagnosticsArguments arguments,
        CancellationToken cancellationToken = default) =>
        SendAsync<DiagnosticsArguments, MirrorPulseControlDiagnosticsResult>(
            MirrorPulseControlCommands.DiagnosticsCollect, arguments, cancellationToken);

    public Task<AdapterPackageReview> ReviewAdapterAsync(AdapterReviewArguments arguments,
        CancellationToken token = default) => SendAsync<AdapterReviewArguments, AdapterPackageReview>(
            MirrorPulseControlCommands.AdapterReview, arguments, token);

    public Task<IReadOnlyList<AdapterPublisher>> ListAdapterPublishersAsync(CancellationToken token = default) =>
        SendAsync<ControlEmptyArguments, IReadOnlyList<AdapterPublisher>>(
            MirrorPulseControlCommands.AdapterPublisherList, new(), token);

    public Task<AdapterPublisher> TrustAdapterPublisherAsync(AdapterPublisherTrustArguments arguments,
        CancellationToken token = default) => SendAsync<AdapterPublisherTrustArguments, AdapterPublisher>(
            MirrorPulseControlCommands.AdapterPublisherTrust, arguments, token);

    public Task<AdapterPublisherRevokeArguments> RevokeAdapterPublisherAsync(AdapterPublisherRevokeArguments arguments,
        CancellationToken token = default) => SendAsync<AdapterPublisherRevokeArguments, AdapterPublisherRevokeArguments>(
            MirrorPulseControlCommands.AdapterPublisherRevoke, arguments, token);

    public Task<MirrorPulseAppStatusResponse> InstallReviewedAsync(string packagePath, string digest,
        CancellationToken token = default) => SendAsync<AdapterInstallArguments, MirrorPulseAppStatusResponse>(
            MirrorPulseControlCommands.AdapterInstall, new(packagePath, digest), token);

    public Task<MirrorPulseAppStatusResponse> InstallAsync(
        string packagePath,
        CancellationToken cancellationToken = default) =>
        SendAsync<AdapterInstallArguments, MirrorPulseAppStatusResponse>(
            MirrorPulseControlCommands.AdapterInstall,
            new(packagePath), cancellationToken);

    public Task<MirrorPulseAppStatusResponse> RemoveAdapterAsync(
        string adapterId,
        string? installId = null,
        bool purge = false,
        CancellationToken cancellationToken = default) =>
        SendAsync<AdapterRemoveArguments, MirrorPulseAppStatusResponse>(
            MirrorPulseControlCommands.AdapterRemove,
            new(adapterId, purge, installId), cancellationToken);

    public Task<MirrorPulseAppStatusResponse> CreateInstanceAsync(
        InstanceCreateArguments arguments,
        CancellationToken cancellationToken = default) =>
        SendAsync<InstanceCreateArguments, MirrorPulseAppStatusResponse>(
            MirrorPulseControlCommands.InstanceCreate, arguments, cancellationToken);

    public Task<MirrorPulseAppStatusResponse> PreviewInstanceRemovalAsync(MirrorPulseControlInstance instance,
        CancellationToken cancellationToken = default) =>
        SendAsync<InstanceRemoveArguments, MirrorPulseAppStatusResponse>(MirrorPulseControlCommands.InstanceRemove,
            new(instance.InstanceId, instance.InstallId, instance.Deployment?.DesiredConfigurationRevision ??
                instance.ConfigurationRevision ?? Guid.Empty, false, Preview: true), cancellationToken);

    public Task<MirrorPulseAppStatusResponse> RemoveInstanceAsync(MirrorPulseControlInstance instance, bool confirmed,
        CancellationToken cancellationToken = default) =>
        SendAsync<InstanceRemoveArguments, MirrorPulseAppStatusResponse>(MirrorPulseControlCommands.InstanceRemove,
            new(instance.InstanceId, instance.InstallId, instance.Deployment?.DesiredConfigurationRevision ??
                instance.ConfigurationRevision ?? Guid.Empty, confirmed), cancellationToken);

    public Task<MirrorPulseAppStatusResponse> RetryInstanceAsync(string instanceId, CancellationToken cancellationToken = default) =>
        SendAsync<InstanceIdArguments, MirrorPulseAppStatusResponse>(
            MirrorPulseControlCommands.InstanceRetry, new(instanceId), cancellationToken);

    public Task<MirrorPulseAppStatusResponse> SetInstanceEnabledAsync(
        string instanceId,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        SendAsync<InstanceEnableArguments, MirrorPulseAppStatusResponse>(
            MirrorPulseControlCommands.InstanceEnable,
            new(instanceId, enabled), cancellationToken);

    public Task<MirrorPulseAppStatusResponse> ConfigureInstanceAsync(
        InstanceConfigureArguments arguments,
        CancellationToken cancellationToken = default) =>
        SendAsync<InstanceConfigureArguments, MirrorPulseAppStatusResponse>(
            MirrorPulseControlCommands.InstanceConfigure, arguments, cancellationToken);

    public Task<AdapterAuthorizationStatus> StartInstanceAuthorizationAsync(InstanceAuthorizationStartArguments arguments,
        CancellationToken cancellationToken = default) => SendAsync<InstanceAuthorizationStartArguments, AdapterAuthorizationStatus>(
            MirrorPulseControlCommands.InstanceAuthorizationStart, arguments, cancellationToken);

    public Task<AdapterAuthorizationStatus> PollInstanceAuthorizationAsync(Guid authorizationId,
        CancellationToken cancellationToken = default) => SendAsync<InstanceAuthorizationArguments, AdapterAuthorizationStatus>(
            MirrorPulseControlCommands.InstanceAuthorizationPoll, new(authorizationId), cancellationToken);

    public Task<AdapterAuthorizationStatus> CancelInstanceAuthorizationAsync(Guid authorizationId,
        CancellationToken cancellationToken = default) => SendAsync<InstanceAuthorizationArguments, AdapterAuthorizationStatus>(
            MirrorPulseControlCommands.InstanceAuthorizationCancel, new(authorizationId), cancellationToken);

    public Task<AdapterUpdateCheck> CheckInstanceUpdateAsync(string instanceId,
        CancellationToken cancellationToken = default) => SendAsync<InstanceIdArguments, AdapterUpdateCheck>(
            MirrorPulseControlCommands.InstanceCheckUpdate, new(instanceId), cancellationToken);

    public Task<AdapterUpdateInstallation> InstallInstanceUpdateAsync(Guid offerId,
        CancellationToken cancellationToken = default) => SendAsync<InstanceInstallUpdateArguments, AdapterUpdateInstallation>(
            MirrorPulseControlCommands.InstanceInstallUpdate, new(offerId), cancellationToken);

    public Task<MirrorPulseAppStatusResponse> SelectInstallationAsync(
        string instanceId,
        string installId,
        CancellationToken cancellationToken = default) =>
        SendAsync<InstanceSelectVersionArguments, MirrorPulseAppStatusResponse>(
            MirrorPulseControlCommands.InstanceSelectVersion,
            new(instanceId, installId), cancellationToken);

    public Task<MirrorPulseAppStatusResponse> SnoozeConflictAsync(
        Guid conflictId,
        CancellationToken cancellationToken = default) =>
        SendAsync<ConflictSnoozeArguments, MirrorPulseAppStatusResponse>(
            MirrorPulseControlCommands.ConflictSnooze,
            new(conflictId), cancellationToken);

    public Task<MirrorPulseAppStatusResponse> ResolveConflictAsync(
        Guid conflictId,
        MirrorPulseConflictAction action,
        string? preservedPath = null,
        CancellationToken cancellationToken = default) =>
        ResolveConflictAsync(new ConflictResolveArguments(conflictId, action, preservedPath), cancellationToken);

    public Task<MirrorPulseAppStatusResponse> ResolveConflictAsync(ConflictResolveArguments request,
        CancellationToken cancellationToken = default) =>
        SendAsync<ConflictResolveArguments, MirrorPulseAppStatusResponse>(
            MirrorPulseControlCommands.ConflictResolve, request, cancellationToken);

    public Task<MirrorPulseControlConflictVersionRefresh> RefreshConflictVersionAsync(Guid commandId, Guid conflictId,
        CancellationToken cancellationToken = default) =>
        SendAsync<ConflictRefreshVersionArguments, MirrorPulseControlConflictVersionRefresh>(
            MirrorPulseControlCommands.ConflictRefreshVersion, new(commandId, conflictId), cancellationToken);

    private async Task<System.IO.Pipes.NamedPipeClientStream> ConnectAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            return await NamedPipeWorkerClient.ConnectAsync(
                _pipeName, _options.ConnectTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or TimeoutException)
        {
            if (_options.EnsureHostStartedAsync is null)
            {
                throw new MirrorPulseControlException(
                    new ControlError(
                        MirrorPulseControlErrorCodes.HostUnavailable,
                        "The MirrorPulse Host is not running.",
                        MirrorPulse.Core.Contracts.ErrorCategory.Network,
                        retryable: true));
            }

            try
            {
                await _options.EnsureHostStartedAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception startException) when (startException is not StackOverflowException and not OutOfMemoryException)
            {
                throw new MirrorPulseControlException(
                    new ControlError(
                        MirrorPulseControlErrorCodes.HostUnavailable,
                        "The MirrorPulse Host could not be started.",
                        MirrorPulse.Core.Contracts.ErrorCategory.Network,
                        retryable: true));
            }
            try
            {
                return await NamedPipeWorkerClient.ConnectAsync(
                    _pipeName, _options.ConnectTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception retryException) when (retryException is IOException or TimeoutException)
            {
                throw new MirrorPulseControlException(
                    new ControlError(
                        MirrorPulseControlErrorCodes.HostUnavailable,
                        "The MirrorPulse Host could not be started.",
                        MirrorPulse.Core.Contracts.ErrorCategory.Network,
                        retryable: true));
            }
        }
    }
}
