namespace MirrorPulse.Control.Contracts;

/// <summary>
/// Stable error codes returned by the versioned control plane.
/// </summary>
public static class MirrorPulseControlErrorCodes
{
    public const string ProtectedRootRenameRequired = "mp.control.protectedRootRenameRequired";
    public const string ConflictChoiceBusy = "mp.control.conflictChoiceBusy";
    public const string InvalidRequest = "mp.control.invalidRequest";
    public const string UnverifiedAdapter = "mp.adapter.unverified";
    public const string UpdateOfferInvalid = "mp.adapter.updateOfferInvalid";
    public const string UpdatePackageInvalid = "mp.adapter.updatePackageInvalid";
    public const string UpdatePublisherUnverified = "mp.adapter.updatePublisherUnverified";
    public const string UpdateSourceUnavailable = "mp.adapter.updateSourceUnavailable";
    public const string UpdateConfigurationRejected = "mp.adapter.updateConfigurationRejected";
    public const string StaleAdapterConfiguration = "mp.control.staleAdapterConfiguration";
    public const string FirstDeploymentAlreadyExists = "mp.control.firstDeploymentAlreadyExists";
    public const string UnknownCommand = "mp.control.unknownCommand";
    public const string ProtocolVersionUnsupported = "mp.control.protocolVersionUnsupported";
    public const string FrameTooLarge = "mp.control.frameTooLarge";
    public const string HostUnavailable = "mp.control.hostUnavailable";
    public const string HostExecutableNotFound = "mp.control.hostExecutableNotFound";
    public const string HostPathUntrusted = "mp.control.hostPathUntrusted";
    public const string SyncLocationUnavailable = "mp.control.syncLocationUnavailable";
    public const string HostStartFailed = "mp.control.hostStartFailed";
    public const string HostStartTimeout = "mp.control.hostStartTimeout";
    public const string RequestTimeout = "mp.control.requestTimeout";
    public const string HostBusy = "mp.control.hostBusy";
    public const string DeploymentResumeBlocked = "mp.control.deploymentResumeBlocked";
    public const string DeploymentRemovalBlocked = "mp.control.deploymentRemovalBlocked";
    public const string RootLabelPendingRemoteBatch = "mp.control.rootLabelPendingRemoteBatch";
    public const string Unauthorized = "mp.control.unauthorized";
    public const string Forbidden = "mp.control.forbidden";
    public const string OperationNotFound = "mp.control.operationNotFound";
    public const string OperationCancelled = "mp.control.operationCancelled";
    public const string Unsupported = "mp.control.unsupported";
    public const string StorageFailure = "mp.control.storageFailure";
    public const string InternalFailure = "mp.control.internalFailure";

    private static readonly HashSet<string> RegistrationCodes = Enum.GetNames<Core.Host.RegistrationStage>()
        .Select(stage => "mp.registration." + stage).ToHashSet(StringComparer.Ordinal);

    // Host text and diagnostic strings are never display authority for either client.
    internal static ControlError ForClient(ControlError error)
    {
        string? message = error.Code switch
        {
            InvalidRequest => "Check the supplied settings and command arguments.",
            UnverifiedAdapter => "The Adapter package or publisher could not be verified.",
            UpdateOfferInvalid => "The Adapter update offer or location is invalid.",
            UpdatePackageInvalid => "The Adapter package identity or file inventory did not match.",
            UpdatePublisherUnverified => "Verify the Adapter signing key and publisher in Settings.",
            UpdateSourceUnavailable => "The Adapter update source is unavailable.",
            UpdateConfigurationRejected => "The candidate configuration was rejected. The previous deployment was retained.",
            StaleAdapterConfiguration => "The Adapter configuration changed. Reload it before saving.",
            FirstDeploymentAlreadyExists => "A deployment already exists. Open it from Home.",
            UnknownCommand or ProtocolVersionUnsupported => "The Host does not support this request. Check the installed version.",
            FrameTooLarge => "The control message exceeds the size limit.",
            SyncLocationUnavailable => "Reconnect the original drive and sync folder and retry.",
            HostUnavailable => "The Host or its storage is unavailable.",
            HostExecutableNotFound or HostPathUntrusted or HostStartFailed => "Check the MirrorPulse Host installation.",
            HostStartTimeout or RequestTimeout => "The control request timed out.",
            HostBusy => "The Host is busy. Try again shortly.",
            ProtectedRootRenameRequired => Core.Host.AdapterConfigurationValidationException.ProtectedRenameMessage,
            ConflictChoiceBusy => "Another conflict resolution is in progress.",
            DeploymentResumeBlocked => "Check the sync folder before resuming synchronization.",
            DeploymentRemovalBlocked => "Resolve outstanding work before removing the deployment.",
            RootLabelPendingRemoteBatch => "Wait for the remote batch to finish before preparing the root label.",
            Unauthorized or Forbidden => "The current user cannot perform this operation.",
            OperationNotFound => "The operation was not found.",
            OperationCancelled => "The operation was cancelled.",
            Unsupported => "The requested operation is not supported.",
            StorageFailure => "The storage operation failed.",
            InternalFailure => "The Host could not complete the operation.",
            _ when RegistrationCodes.Contains(error.Code) => "Registration maintenance stopped. Check pending changes and the current registration before retrying.",
            _ => null
        };
        if (message is null)
            return new(InternalFailure, "The Host returned an unknown error.", Core.Contracts.ErrorCategory.Protocol);
        return new(error.Code, message, error.Category, error.Retryable,
            Guid.TryParse(error.DiagnosticId, out var id) ? id.ToString("N") : null);
    }
}
