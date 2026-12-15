using System.Runtime.Versioning;
using CfSharp;
using MirrorPulse.CloudFiles.CfSharp;
using MirrorPulse.Core.CloudFiles;

namespace MirrorPulse.CloudFiles.CfSharp.Tests;

[SupportedOSPlatform("windows10.0.16299")]
[TestClass]
public sealed class MirrorPulseAvailabilityPinBridgeTests
{
    [TestMethod]
    [SupportedOSPlatform("windows10.0.26100")]
    public void ReleaseRequiresPositiveSynchronizationAndKnownZeroModifiedBytes()
    {
        Assert.IsTrue(MirrorPulseFileAvailability.IsClean(CloudSynchronizationState.InSync, 0));
        Assert.IsFalse(MirrorPulseFileAvailability.IsClean(CloudSynchronizationState.InSync, 1));
        Assert.IsFalse(MirrorPulseFileAvailability.IsClean(CloudSynchronizationState.InSync, null));
        Assert.IsFalse(MirrorPulseFileAvailability.IsClean(CloudSynchronizationState.NotInSync, 0));
        Assert.IsFalse(MirrorPulseFileAvailability.IsClean(default, 0));
    }

    [TestMethod]
    [SupportedOSPlatform("windows10.0.26100")]
    public void UnobservedBirthIdStillRequiresALiveIdAndRejectsAnyRecordedMismatch()
    {
        MirrorPulseFileAvailability.RequireMatchingFileId(null, 5);
        MirrorPulseFileAvailability.RequireMatchingFileId(5, 5);
        Assert.ThrowsExactly<InvalidOperationException>(() => MirrorPulseFileAvailability.RequireMatchingFileId(6, 5));
        Assert.ThrowsExactly<InvalidOperationException>(() => MirrorPulseFileAvailability.RequireMatchingFileId(null, null));
        Assert.ThrowsExactly<InvalidOperationException>(() => MirrorPulseFileAvailability.RequireMatchingFileId(5, null));
    }

    [TestMethod]
    public async Task ApplyForwardsAvailabilityThenPinPolicy()
    {
        var operations = new RecordingOperations();
        var bridge = new MirrorPulseAvailabilityPinBridge(operations);

        var result = await bridge.ApplyAsync(
            CloudAvailabilityTarget.LocallyAvailable,
            CloudPinTarget.Pinned);

        Assert.AreEqual(CloudAvailabilityTarget.LocallyAvailable, operations.Availability);
        Assert.AreEqual(CloudPinTarget.Pinned, operations.PinState);
        Assert.IsNull(result.Availability);
        Assert.IsNull(result.PinState);
    }

    private sealed class RecordingOperations : IMirrorPulseAvailabilityPinOperations
    {
        public CloudAvailabilityTarget? Availability { get; private set; }
        public CloudPinTarget? PinState { get; private set; }

        public ValueTask<CloudAvailabilityChangeResult> SetAvailabilityAsync(
            CloudAvailabilityTarget target,
            CancellationToken cancellationToken)
        {
            Availability = target;
            return ValueTask.FromResult<CloudAvailabilityChangeResult>(default!);
        }

        public ValueTask<CloudStateChangeResult> SetPinStateAsync(
            CloudPinTarget target,
            CancellationToken cancellationToken)
        {
            PinState = target;
            return ValueTask.FromResult<CloudStateChangeResult>(default!);
        }
    }
}
