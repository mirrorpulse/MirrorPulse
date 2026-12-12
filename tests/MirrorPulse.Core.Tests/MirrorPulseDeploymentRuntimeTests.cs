using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class MirrorPulseDeploymentRuntimeTests
{
    [TestMethod]
    [DataRow(true, "Quarantined", false, MirrorPulseDeploymentEffectiveState.Quarantined, MirrorPulseDeploymentStateReason.WorkerRestartLimitReached)]
    [DataRow(true, "Restarting", false, MirrorPulseDeploymentEffectiveState.Starting, MirrorPulseDeploymentStateReason.WorkerNotConnected)]
    [DataRow(false, "Connected", false, MirrorPulseDeploymentEffectiveState.Stopped, MirrorPulseDeploymentStateReason.Disabled)]
    [DataRow(true, "Connected", false, MirrorPulseDeploymentEffectiveState.Stopped, MirrorPulseDeploymentStateReason.WorkerNotConnected)]
    [DataRow(true, "Starting", false, MirrorPulseDeploymentEffectiveState.Starting, MirrorPulseDeploymentStateReason.WorkerNotConnected)]
    [DataRow(true, "Worker failed", false, MirrorPulseDeploymentEffectiveState.Failed, MirrorPulseDeploymentStateReason.WorkerFailed)]
    [DataRow(true, "Worker error", true, MirrorPulseDeploymentEffectiveState.Failed, MirrorPulseDeploymentStateReason.ConfigurationRequired)]
    public void PersistedPhaseCannotSubstituteForAnEffectiveWorker(bool enabled, string phase, bool needsConfiguration,
        MirrorPulseDeploymentEffectiveState expected, MirrorPulseDeploymentStateReason reason)
    {
        var deployment = CreateInstance(enabled);
        var state = MirrorPulseDeploymentRuntime.Observe(deployment, "2.0.0", null, phase, needsConfiguration);
        Assert.AreEqual(enabled ? MirrorPulseDeploymentDesiredState.Enabled : MirrorPulseDeploymentDesiredState.Disabled, state.DesiredState);
        Assert.AreEqual(deployment.InstallId.ToString(), state.DesiredInstallId);
        Assert.AreEqual("2.0.0", state.DesiredVersion);
        Assert.AreEqual(expected, state.EffectiveState);
        Assert.AreEqual(reason, state.Reason);
        Assert.IsNull(state.EffectiveInstallId);
        Assert.IsNull(state.EffectiveVersion);
        Assert.IsNull(state.WorkerSessionId);
    }

    [TestMethod]
    public void RequestedChangeRetainsTheActualConnectedVersionAndSession()
    {
        var desired = CreateInstance(enabled: true) with { ConfigurationRevision = Guid.NewGuid() };
        var actual = new MirrorPulseWorkerConnection(InstallId.New(), "1.9.0", Guid.NewGuid(), WorkerSessionId.New());
        var state = MirrorPulseDeploymentRuntime.Observe(desired, "2.0.0", actual, "Connected", false);

        Assert.AreEqual(MirrorPulseDeploymentEffectiveState.Connected, state.EffectiveState);
        Assert.AreEqual(MirrorPulseDeploymentStateReason.PackageChangePending, state.Reason);
        Assert.AreEqual("2.0.0", state.DesiredVersion);
        Assert.AreEqual("1.9.0", state.EffectiveVersion);
        Assert.AreEqual(actual.InstallId.ToString(), state.EffectiveInstallId);
        Assert.AreEqual(actual.ConfigurationRevision, state.EffectiveConfigurationRevision);
        Assert.AreEqual(actual.SessionId.ToString(), state.WorkerSessionId);

        state = MirrorPulseDeploymentRuntime.Observe(desired, "2.0.0", actual with { InstallId = desired.InstallId, Version = "2.0.0" },
            "Connected", false);
        Assert.AreEqual(MirrorPulseDeploymentStateReason.ConfigurationChangePending, state.Reason);
    }

    [TestMethod]
    public void DisabledDeploymentReportsTheOldSessionUntilItActuallyStops()
    {
        var deployment = CreateInstance(enabled: false);
        var actual = new MirrorPulseWorkerConnection(deployment.InstallId, "2.0.0", null, WorkerSessionId.New());
        var state = MirrorPulseDeploymentRuntime.Observe(deployment, "2.0.0", actual, "Connected", false);

        Assert.AreEqual(MirrorPulseDeploymentDesiredState.Disabled, state.DesiredState);
        Assert.AreEqual(MirrorPulseDeploymentEffectiveState.Stopping, state.EffectiveState);
        Assert.AreEqual(actual.SessionId.ToString(), state.WorkerSessionId);
        Assert.AreEqual(MirrorPulseDeploymentStateReason.Disabled, state.Reason);
    }

    private static AdapterInstance CreateInstance(bool enabled) =>
        new(AdapterId.Parse("example.storage"), InstallId.New(), InstanceId.New(), "Storage",
            new Dictionary<string, string>(), [], "file-cache", "transfer-cache", enabled,
            AdapterLifecycleState.Configured, null, DateTimeOffset.UnixEpoch);
}
