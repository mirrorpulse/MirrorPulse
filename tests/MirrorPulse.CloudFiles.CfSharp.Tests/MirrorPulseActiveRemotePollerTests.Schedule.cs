using CfSharp;
using MirrorPulse.CloudFiles.CfSharp;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;

namespace MirrorPulse.CloudFiles.CfSharp.Tests;

public sealed partial class MirrorPulseActiveRemotePollerTests
{
    [TestMethod]
    public async Task NetworkRecoveryWakesOnlyEligibleOfflineBacklogsAndClearsDegradedHealth()
    {
        var offline = AdmissionRoot("Offline");
        var disabled = AdmissionRoot("Disabled");
        var source = new BackgroundPollSource(InstanceId.New());
        await using var poller = new MirrorPulseActiveRemotePoller(source,
            [AdmissionAdapter(offline), AdmissionAdapter(disabled)], [offline, disabled],
            (_, _, _) => throw new InvalidOperationException(), interval: TimeSpan.FromMinutes(1));
        foreach (var root in new[] { offline, disabled })
            await Assert.ThrowsExactlyAsync<AdapterWorkerOperationException>(() => poller.PollOnceAsync(root.InstanceId).AsTask());
        Assert.IsTrue(poller.HasFailures);
        poller.SetEnabled(disabled.InstanceId, false);
        source.AllowRemoteRead.TrySetResult();
        await poller.StartAsync();
        using var trigger = new MirrorPulseNetworkStateTrigger(false, _ =>
        {
            Assert.IsFalse(poller.NotifyNetworkRestored(disabled));
            Assert.IsTrue(poller.NotifyNetworkRestored(offline));
            return ValueTask.CompletedTask;
        });
        await trigger.ObserveAsync(true);
        await trigger.ObserveAsync(true);
        await source.ReconnectedRead.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (poller.HasFailures) await Task.Delay(10, timeout.Token);
        Assert.IsFalse(poller.NotifyNetworkRestored(offline));
        Assert.AreEqual(3, source.OfflineReads);
    }

    [TestMethod]
    public async Task HotActivationAddsOneScheduleAndDisableBlocksEvenForcedRefresh()
    {
        var blocked = AdmissionRoot("Existing");
        var added = AdmissionRoot("New");
        var source = new BackgroundPollSource(blocked.InstanceId);
        source.AllowRemoteRead.TrySetResult();
        await using var poller = new MirrorPulseActiveRemotePoller(source, [AdmissionAdapter(blocked)],
            [blocked], (_, _, _) => throw new InvalidOperationException("An empty source has no changes."),
            interval: TimeSpan.FromMinutes(1), currentRoots: () => [blocked, added]);
        await poller.StartAsync();
        await source.BlockedRead.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsFalse(await poller.RefreshAsync(added.InstanceId, true));
        poller.SetEnabled(added.InstanceId, true);
        poller.SetEnabled(added.InstanceId, true);
        await source.ReconnectedRead.Task.WaitAsync(TimeSpan.FromSeconds(5));
        poller.SetEnabled(added.InstanceId, false);
        Assert.IsFalse(await poller.RefreshAsync(added.InstanceId, true));
        Assert.AreEqual(1, source.OfflineReads);
        poller.SetEnabled(added.InstanceId, true);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (source.OfflineReads < 2) await Task.Delay(10, timeout.Token);
        Assert.AreEqual(2, source.OfflineReads);
    }

    [TestMethod]
    public async Task DisconnectedDeploymentWaitsAndReconnectsWhileAnotherDeploymentIsStillBlocked()
    {
        var blocked = AdmissionRoot("Slow");
        var offline = AdmissionRoot("Offline");
        var source = new BackgroundPollSource(blocked.InstanceId);
        await using var poller = new MirrorPulseActiveRemotePoller(source, [AdmissionAdapter(blocked), AdmissionAdapter(offline)],
            [blocked, offline], (_, _, _) => throw new InvalidOperationException("Empty sources cannot generate a batch."),
            interval: TimeSpan.FromMinutes(1));

        await poller.StartAsync();
        await source.BlockedRead.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await source.FailedRead.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsFalse(await poller.RefreshAsync(offline.InstanceId, force: false));
        Assert.AreEqual(1, source.OfflineReads);
        var retry = poller.ReadRootStatus(offline);
        Assert.AreEqual("Retrying", retry.Phase);
        Assert.AreEqual("RootOffline", retry.Reason);
        Assert.IsTrue(retry.NextAttemptAt > DateTimeOffset.UtcNow.AddSeconds(30));

        source.AllowRemoteRead.TrySetResult();
        poller.NotifyWorkerConnected(offline.InstanceId);
        await source.ReconnectedRead.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (poller.ReadRootStatus(offline).Phase != "Current") await Task.Delay(10, timeout.Token);
        var recovered = poller.ReadRootStatus(offline);
        Assert.IsNull(recovered.Reason);
        Assert.IsNull(recovered.NextAttemptAt);
        Assert.IsNotNull(recovered.LastSuccessfulScan);
        Assert.AreEqual(2, source.OfflineReads);
        Assert.AreEqual("Waiting", poller.ReadRootStatus(blocked).Phase);
    }

    private sealed class BackgroundPollSource(InstanceId slow) : IMirrorPulseDirectoryPageSource
    {
        internal readonly TaskCompletionSource BlockedRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource FailedRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource ReconnectedRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource AllowRemoteRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _offlineReads;
        internal int OfflineReads => Volatile.Read(ref _offlineReads);

        public async ValueTask<CloudRemoteDirectoryPage> ReadPageAsync(InstanceId instanceId, string normalizedPath,
            ReadOnlyMemory<byte> continuationCursor, int pageSize, CancellationToken cancellationToken)
        {
            if (instanceId == slow)
            {
                BlockedRead.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            Interlocked.Increment(ref _offlineReads);
            if (!AllowRemoteRead.Task.IsCompleted)
            {
                FailedRead.TrySetResult();
                throw new AdapterWorkerOperationException("RootOffline");
            }

            ReconnectedRead.TrySetResult();
            return new([], ReadOnlyMemory<byte>.Empty, true);
        }
    }
}
