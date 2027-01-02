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
    public void ShellAvailabilityRequiresExplicitIntentAndCleanContent()
    {
        static bool? Request(CloudPinState pin, CloudContentAvailability content, long? modified = 0,
            CloudSynchronizationState state = CloudSynchronizationState.InSync) =>
            MirrorPulseFileAvailability.ShellRequest(pin, content, state, modified);

        const CloudContentAvailability online = CloudContentAvailability.OnlineOnly;
        const CloudContentAvailability local = CloudContentAvailability.FullyAvailable;
        Assert.AreEqual(true, Request(CloudPinState.Pinned, online));
        Assert.AreEqual(false, Request(CloudPinState.Unpinned, local));
        Assert.IsNull(Request(CloudPinState.Pinned, local));
        Assert.IsNull(Request(CloudPinState.Unpinned, online));
        Assert.IsNull(Request(CloudPinState.Unspecified, local));
        Assert.IsNull(Request(CloudPinState.Unpinned, local, 1));
        Assert.IsNull(Request(CloudPinState.Unpinned, local, null));
        Assert.IsNull(Request(CloudPinState.Unpinned, local, 0, CloudSynchronizationState.NotInSync));
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(3)]
    [SupportedOSPlatform("windows10.0.26100")]
    public async Task ReleaseRechecksEvidenceBeforeRetryingAnOplockFailure(int busyCalls)
    {
        var checks = 0;
        var calls = 0;
        var result = await MirrorPulseFileAvailability.ApplyWithOplockRetryAsync(false,
            () => { checks++; return ValueTask.CompletedTask; },
            () =>
            {
                Assert.AreEqual(++calls, checks);
                return calls <= busyCalls ? ValueTask.FromException<int>(new IOException("busy", unchecked((int)0x80070322))) :
                    ValueTask.FromResult(42);
            });
        Assert.AreEqual(42, result);
        Assert.AreEqual(busyCalls + 1, calls);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(3)]
    [SupportedOSPlatform("windows10.0.26100")]
    public async Task NewEvidenceStopsReleaseBeforeAnotherWrite(int validAttempts)
    {
        var calls = 0;
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            MirrorPulseFileAvailability.ApplyWithOplockRetryAsync(false,
                () => calls < validAttempts ? ValueTask.CompletedTask : throw new InvalidOperationException("changed"),
                () =>
                {
                    calls++;
                    return ValueTask.FromException<int>(new IOException("busy", unchecked((int)0x80070322)));
                }).AsTask());
        Assert.AreEqual(validAttempts, calls);
    }

    [TestMethod]
    [DataRow(false, 802, 5)]
    [DataRow(true, 802, 1)]
    [DataRow(false, 5, 1)]
    [SupportedOSPlatform("windows10.0.26100")]
    public async Task OnlyTransientReleaseFailuresHaveABoundedRetry(bool pin, int code, int expected)
    {
        var calls = 0;
        var failure = new IOException("failed", unchecked((int)0x80070000) | code);
        var actual = await Assert.ThrowsExactlyAsync<IOException>(() =>
            MirrorPulseFileAvailability.ApplyWithOplockRetryAsync(pin, () => ValueTask.CompletedTask,
                () => { calls++; return ValueTask.FromException<int>(failure); }).AsTask());
        Assert.AreSame(failure, actual);
        Assert.AreEqual(expected, calls);
    }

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
