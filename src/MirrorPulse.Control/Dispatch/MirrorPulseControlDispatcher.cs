using System.IO.Pipes;
using System.Text.Json;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Core.Contracts;

namespace MirrorPulse.Control.Dispatch;

public delegate ValueTask<TResult> MirrorPulseControlCommandHandler<TArguments, TResult>(
    TArguments arguments,
    CancellationToken cancellationToken);

/// <summary>
/// Resolves versioned command names and translates handler failures into safe responses.
/// </summary>
public sealed class MirrorPulseControlDispatcher
{
    private readonly Dictionary<string, Func<ControlRequestEnvelope, CancellationToken,
        ValueTask<ControlResponseEnvelope>>> _handlers = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> RegisteredCommands => _handlers.Keys.ToArray();

    public void Register<TArguments, TResult>(
        string command,
        MirrorPulseControlCommandHandler<TArguments, TResult> handler)
        where TArguments : IMirrorPulseControlArguments
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            throw new ArgumentException("A command name is required.", nameof(command));
        }

        ArgumentNullException.ThrowIfNull(handler);
        var normalizedCommand = command.Trim();
        if (!_handlers.TryAdd(normalizedCommand, InvokeAsync))
        {
            throw new InvalidOperationException($"The control command '{normalizedCommand}' is already registered.");
        }

        async ValueTask<ControlResponseEnvelope> InvokeAsync(
            ControlRequestEnvelope request,
            CancellationToken cancellationToken)
        {
            TArguments arguments = DeserializeArguments<TArguments>(request.Arguments);
            TResult result = await handler(arguments, cancellationToken).ConfigureAwait(false);
            if (result is null)
            {
                return ControlResponseEnvelope.Success(request.RequestId);
            }

            using var resultDocument = JsonDocument.Parse(MirrorPulseControlJsonCodec.Serialize(result));
            return ControlResponseEnvelope.Success(request.RequestId, resultDocument.RootElement.Clone());
        }
    }

    public async ValueTask<ControlResponseEnvelope> DispatchAsync(
        ControlRequestEnvelope request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_handlers.TryGetValue(request.Command, out var handler))
        {
            return ControlResponseEnvelope.Failure(
                request.RequestId,
                new ControlError(
                    MirrorPulseControlErrorCodes.UnknownCommand,
                    $"The control command '{request.Command}' is not supported.",
                    ErrorCategory.Unsupported));
        }

        try
        {
            return await handler(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when ((request.Command is MirrorPulseControlCommands.AdapterReview or
            MirrorPulseControlCommands.AdapterPublisherTrust) &&
            (exception is System.Security.Cryptography.CryptographicException or InvalidDataException or
                FileNotFoundException or JsonException or FormatException or KeyNotFoundException or BadImageFormatException))
        {
            return ControlResponseEnvelope.Failure(request.RequestId, new ControlError(
                MirrorPulseControlErrorCodes.UnverifiedAdapter, "Adapter verification failed.", ErrorCategory.Validation));
        }
        catch (Exception exception) when (exception is not StackOverflowException and not OutOfMemoryException)
        {
            string? code = request.Command switch
            {
                MirrorPulseControlCommands.InstanceCheckUpdate or MirrorPulseControlCommands.InstanceInstallUpdate or
                    MirrorPulseControlCommands.InstanceSelectVersion => exception switch
                    {
                        System.Security.Cryptography.CryptographicException => MirrorPulseControlErrorCodes.UpdatePublisherUnverified,
                        Core.Host.AdapterConfigurationValidationException when request.Command == MirrorPulseControlCommands.InstanceSelectVersion
                            => MirrorPulseControlErrorCodes.UpdateConfigurationRejected,
                        InvalidDataException when request.Command == MirrorPulseControlCommands.InstanceCheckUpdate
                            => MirrorPulseControlErrorCodes.UpdateOfferInvalid,
                        InvalidDataException or BadImageFormatException or FormatException or KeyNotFoundException
                            => MirrorPulseControlErrorCodes.UpdatePackageInvalid,
                        FileNotFoundException or DirectoryNotFoundException or HttpRequestException
                            when request.Command == MirrorPulseControlCommands.InstanceInstallUpdate
                            => MirrorPulseControlErrorCodes.UpdateSourceUnavailable,
                        _ => null,
                    },
                _ => null,
            };
            if (code is not null)
                return ControlResponseEnvelope.Failure(request.RequestId,
                    MirrorPulseControlErrorCodes.ForClient(new ControlError(code, "Adapter update failed.", ErrorCategory.Validation)));
            return ControlResponseEnvelope.Failure(
                request.RequestId,
                MirrorPulseControlErrorMapper.FromException(exception));
        }
    }

    private static TArguments DeserializeArguments<TArguments>(JsonElement arguments)
        where TArguments : IMirrorPulseControlArguments
    {
        var payload = System.Text.Encoding.UTF8.GetBytes(arguments.GetRawText());
        return MirrorPulseControlJsonCodec.Deserialize<TArguments>(payload);
    }
}

public sealed class OperationNotFoundException() : Exception("The operation was not found.");

public sealed class FirstDeploymentAlreadyExistsException() : Exception("A deployment already exists.");

/// <summary>
/// Maps implementation exceptions to stable, non-sensitive control errors.
/// </summary>
public static class MirrorPulseControlErrorMapper
{
    public static ControlError FromException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception switch
        {
            MirrorPulse.Core.Host.RegistrationMaintenanceException maintenance => new ControlError(
                "mp.registration." + maintenance.Stage, maintenance.Message, ErrorCategory.Native),
            MirrorPulse.Core.Sync.MirrorPulseTransferAdmissionBusyException => new ControlError(
                MirrorPulseControlErrorCodes.HostBusy,
                "Original local work must settle before a new transfer can be admitted.",
                ErrorCategory.Native,
                retryable: true),
            MirrorPulse.Core.Sync.MirrorPulseRootLabelPendingRemoteBatchException => new ControlError(
                MirrorPulseControlErrorCodes.RootLabelPendingRemoteBatch,
                "The current remote batch must settle before preparing the root Label. Retry the preparation.",
                ErrorCategory.Conflict,
                retryable: true),
            MirrorPulse.Core.Conflicts.ConflictChoiceBusyException busy => new ControlError(
                MirrorPulseControlErrorCodes.ConflictChoiceBusy, busy.Message, ErrorCategory.Conflict),
            MirrorPulse.Core.Host.DeploymentResumeException => new ControlError(
                MirrorPulseControlErrorCodes.DeploymentResumeBlocked,
                "The sync folder could not be verified during resume.", ErrorCategory.Conflict),
            MirrorPulse.Core.Host.DeploymentRemovalException blocked => new ControlError(
                MirrorPulseControlErrorCodes.DeploymentRemovalBlocked, blocked.Message, ErrorCategory.Conflict),
            MirrorPulse.Core.Host.AdapterConfigurationRevisionException => new ControlError(
                MirrorPulseControlErrorCodes.StaleAdapterConfiguration,
                "The Adapter configuration changed. Reload it before saving.",
                ErrorCategory.Conflict,
                retryable: true),
            FirstDeploymentAlreadyExistsException => new ControlError(
                MirrorPulseControlErrorCodes.FirstDeploymentAlreadyExists,
                "A deployment already exists. Open it from Home.", ErrorCategory.Conflict),
            MirrorPulse.Core.Host.AdapterConfigurationValidationException { RequiresProtectedRename: true } => new ControlError(
                MirrorPulseControlErrorCodes.ProtectedRootRenameRequired,
                MirrorPulse.Core.Host.AdapterConfigurationValidationException.ProtectedRenameMessage, ErrorCategory.Validation),
            MirrorPulse.Core.Host.AdapterConfigurationValidationException validation => new ControlError(
                MirrorPulseControlErrorCodes.InvalidRequest, validation.Message, ErrorCategory.Validation),
            OperationNotFoundException => new ControlError(
                MirrorPulseControlErrorCodes.OperationNotFound, "The operation was not found.", ErrorCategory.Validation),
            OperationCanceledException => new ControlError(
                MirrorPulseControlErrorCodes.OperationCancelled,
                "The operation was cancelled.",
                ErrorCategory.Cancelled),
            TimeoutException => new ControlError(
                MirrorPulseControlErrorCodes.RequestTimeout,
                "The operation timed out.",
                ErrorCategory.Network,
                retryable: true),
            UnauthorizedAccessException => new ControlError(
                MirrorPulseControlErrorCodes.Unauthorized,
                "The operation is not authorized for the current user.",
                ErrorCategory.Authorization),
            NotSupportedException => new ControlError(
                MirrorPulseControlErrorCodes.Unsupported,
                "The requested operation is not supported.",
                ErrorCategory.Unsupported),
            IOException => new ControlError(
                MirrorPulseControlErrorCodes.HostUnavailable,
                "The Host or one of its storage dependencies is unavailable.",
                ErrorCategory.Network,
                retryable: true),
            ArgumentException or JsonException or InvalidDataException => new ControlError(
                MirrorPulseControlErrorCodes.InvalidRequest,
                "The control request is invalid.",
                ErrorCategory.Validation),
            _ => new ControlError(
                MirrorPulseControlErrorCodes.InternalFailure,
                "The Host could not complete the operation.",
                ErrorCategory.Native,
                diagnosticId: Guid.NewGuid().ToString("N"))
        };
    }
}
