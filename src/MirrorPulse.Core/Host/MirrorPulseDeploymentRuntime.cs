using System.Text.Json.Serialization;
using MirrorPulse.Core.Contracts;

namespace MirrorPulse.Core.Host;

[JsonConverter(typeof(JsonStringEnumConverter<MirrorPulseDeploymentDesiredState>))]
public enum MirrorPulseDeploymentDesiredState
{
    Disabled,
    Enabled
}

[JsonConverter(typeof(JsonStringEnumConverter<MirrorPulseDeploymentEffectiveState>))]
public enum MirrorPulseDeploymentEffectiveState
{
    Stopped,
    Starting,
    Connected,
    Stopping,
    Failed,
    Quarantined
}

[JsonConverter(typeof(JsonStringEnumConverter<MirrorPulseDeploymentStateReason>))]
public enum MirrorPulseDeploymentStateReason
{
    ConfigurationRequired,
    PackageChangePending,
    ConfigurationChangePending,
    Disabled,
    WorkerNotConnected,
    WorkerFailed,
    WorkerRestartLimitReached
}

/// <summary>The exact package and configuration used by a Worker after its Connected handshake.</summary>
public sealed record MirrorPulseWorkerConnection(InstallId InstallId, string Version,
    Guid? ConfigurationRevision, WorkerSessionId SessionId)
{
    internal int ProcessId { get; init; }
}

/// <summary>The requested configuration and the live state observed by the owning Host.</summary>
public sealed record MirrorPulseDeploymentRuntime(
    MirrorPulseDeploymentDesiredState DesiredState, string DesiredInstallId, string DesiredVersion,
    Guid? DesiredConfigurationRevision, MirrorPulseDeploymentEffectiveState EffectiveState,
    string? EffectiveInstallId, string? EffectiveVersion, Guid? EffectiveConfigurationRevision,
    string? WorkerSessionId, MirrorPulseDeploymentStateReason? Reason)
{
    public static MirrorPulseDeploymentRuntime Observe(AdapterInstance instance, string desiredVersion,
        MirrorPulseWorkerConnection? connection, string? phase, bool configurationRequired)
    {
        var desired = instance.Enabled ? MirrorPulseDeploymentDesiredState.Enabled : MirrorPulseDeploymentDesiredState.Disabled;
        var effective = (instance.Enabled, connection, phase) switch
        {
            (false, null, _) => MirrorPulseDeploymentEffectiveState.Stopped,
            (false, not null, _) => MirrorPulseDeploymentEffectiveState.Stopping,
            (true, not null, _) => MirrorPulseDeploymentEffectiveState.Connected,
            (true, null, "Starting" or "Restarting") => MirrorPulseDeploymentEffectiveState.Starting,
            (true, null, "Quarantined") => MirrorPulseDeploymentEffectiveState.Quarantined,
            (true, null, "Worker failed" or "Worker error") => MirrorPulseDeploymentEffectiveState.Failed,
            _ => MirrorPulseDeploymentEffectiveState.Stopped
        };
        MirrorPulseDeploymentStateReason? reason = (effective, connection) switch
        {
            _ when !instance.Enabled => MirrorPulseDeploymentStateReason.Disabled,
            (_, { } ready) when ready.InstallId != instance.InstallId => MirrorPulseDeploymentStateReason.PackageChangePending,
            (_, { } ready) when ready.ConfigurationRevision != instance.ConfigurationRevision => MirrorPulseDeploymentStateReason.ConfigurationChangePending,
            (MirrorPulseDeploymentEffectiveState.Quarantined, _) => MirrorPulseDeploymentStateReason.WorkerRestartLimitReached,
            _ when configurationRequired => MirrorPulseDeploymentStateReason.ConfigurationRequired,
            (MirrorPulseDeploymentEffectiveState.Failed, _) => MirrorPulseDeploymentStateReason.WorkerFailed,
            (_, null) => MirrorPulseDeploymentStateReason.WorkerNotConnected,
            _ => null
        };
        return new(desired, instance.InstallId.ToString(), desiredVersion, instance.ConfigurationRevision, effective,
            connection?.InstallId.ToString(), connection?.Version, connection?.ConfigurationRevision, connection?.SessionId.ToString(), reason);
    }
}
