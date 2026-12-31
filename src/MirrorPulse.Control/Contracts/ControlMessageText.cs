using MirrorPulse.Adapter.Sdk;
using MirrorPulse.Core;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.Localization;

namespace MirrorPulse.Control.Contracts;

/// <summary>Localizes stable control codes without displaying arbitrary server text or inputs.</summary>
public static class ControlMessageText
{
    public static bool CanRecoverOnHostReady(string? code) => code is
        MirrorPulseControlErrorCodes.RequestTimeout or MirrorPulseControlErrorCodes.HostStartTimeout
        or MirrorPulseControlErrorCodes.HostUnavailable;

    public static bool CanOfferCatalogBackup(string? code) => code is
        "mp.catalog.CatalogVersionUnsupported" or "mp.catalog.CatalogCorrupt" or "mp.catalog.CatalogRecoveryRequired";

    public static string Describe(string code, ProductText text)
    {
        ArgumentNullException.ThrowIfNull(code);
        ArgumentNullException.ThrowIfNull(text);
        if (code == "mp.platform.unsupported")
            return text.Format("Error.Platform", text.LeftToRight(ProductInfo.Name));
        string key = code switch
        {
            "mp.control.invalidResponse" => "Error.InvalidResponse",
            MirrorPulseControlErrorCodes.SyncLocationUnavailable => "Location.Recover",
            ConfigurationReadException.Code => "Error.ConfigurationRead",
            MirrorPulseControlErrorCodes.FirstDeploymentAlreadyExists => "Error.FirstDeployment",
            MirrorPulseControlErrorCodes.UnverifiedAdapter => "Install.Unverified",
            MirrorPulseControlErrorCodes.UpdateOfferInvalid => "Error.UpdateOfferInvalid",
            MirrorPulseControlErrorCodes.UpdatePackageInvalid => "Error.UpdatePackageInvalid",
            MirrorPulseControlErrorCodes.UpdatePublisherUnverified => "Error.UpdatePublisherUnverified",
            MirrorPulseControlErrorCodes.UpdateSourceUnavailable => "Error.UpdateSourceUnavailable",
            MirrorPulseControlErrorCodes.UpdateConfigurationRejected => "Error.UpdateConfigurationRejected",
            MirrorPulseControlErrorCodes.StaleAdapterConfiguration => "Error.Stale",
            MirrorPulseControlErrorCodes.ProtectedRootRenameRequired => "Error.ProtectedRename",
            MirrorPulseControlErrorCodes.HostUnavailable => "Error.HostUnavailable",
            MirrorPulseControlErrorCodes.HostExecutableNotFound or MirrorPulseControlErrorCodes.HostPathUntrusted
                or MirrorPulseControlErrorCodes.HostStartFailed => "Error.HostInstall",
            MirrorPulseControlErrorCodes.RequestTimeout or MirrorPulseControlErrorCodes.HostStartTimeout => "Error.Timeout",
            MirrorPulseControlErrorCodes.OperationCancelled => "Error.Cancelled",
            MirrorPulseControlErrorCodes.HostBusy or MirrorPulseControlErrorCodes.ConflictChoiceBusy => "Error.Busy",
            MirrorPulseControlErrorCodes.Forbidden or MirrorPulseControlErrorCodes.Unauthorized => "Error.Access",
            MirrorPulseControlErrorCodes.StorageFailure => "Error.Storage",
            MirrorPulseControlErrorCodes.FrameTooLarge => "Error.RequestSize",
            MirrorPulseControlErrorCodes.DeploymentResumeBlocked => "Error.ResumeBlocked",
            MirrorPulseControlErrorCodes.DeploymentRemovalBlocked => "Error.RemovalBlocked",
            MirrorPulseControlErrorCodes.RootLabelPendingRemoteBatch => "Error.RenameWait",
            MirrorPulseControlErrorCodes.OperationNotFound => "Error.OperationMissing",
            MirrorPulseControlErrorCodes.Unsupported or MirrorPulseControlErrorCodes.UnknownCommand or
                MirrorPulseControlErrorCodes.ProtocolVersionUnsupported => "Error.Unsupported",
            MirrorPulseControlErrorCodes.InvalidRequest or "mp.cli.usage" or "mp.cli.validation" => "Error.Invalid",
            "mp.catalog.CatalogVersionUnsupported" => "Error.CatalogVersion",
            "mp.catalog.CatalogStorageFull" => "Error.CatalogFull",
            "mp.catalog.CatalogUnavailable" => "Error.CatalogUnavailable",
            "mp.catalog.CatalogInUse" => "Error.CatalogInUse",
            "mp.catalog.CatalogCorrupt" => "Error.CatalogCorrupt",
            "mp.catalog.CatalogRecoveryRequired" => "Error.CatalogRecovery",
            _ when code.StartsWith("mp.catalog.", StringComparison.Ordinal) => "QuickStart.Review",
            _ when code.StartsWith("mp.registration.", StringComparison.Ordinal) => "Error.Registration",
            _ => "Error.General",
        };
        return text.Get(key);
    }

    public static string DescribeAdapterHealth(AdapterHealthReason reason, ProductText text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Strings.GetValueOrDefault("Health." + reason) ?? text.Get("Health.WorkerFailure");
    }

    public static string FormatDeployment(string name, MirrorPulseDeploymentRuntime state, ProductText text)
    {
        string running = state.EffectiveVersion is { } version ? $" ({text.LeftToRight(version)})" : string.Empty;
        string reason = state.Reason is { } detail and not MirrorPulseDeploymentStateReason.Disabled
            ? " · " + DeploymentValue(detail, text) : string.Empty;
        return text.Format("Deployment.Summary", name, DeploymentValue(state.DesiredState, text),
            text.LeftToRight(state.DesiredVersion), DeploymentValue(state.EffectiveState, text), running, reason);
    }

    private static string DeploymentValue<T>(T value, ProductText text) where T : struct, Enum =>
        text.Strings.GetValueOrDefault("Deployment." + value) ?? text.LeftToRight(value.ToString());

    public static string DescribeOperationState(string state, ProductText text) =>
        text.Strings.GetValueOrDefault("Operation.State." + state) ?? text.LeftToRight(state);
}
