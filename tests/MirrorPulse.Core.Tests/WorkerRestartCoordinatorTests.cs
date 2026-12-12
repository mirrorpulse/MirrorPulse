using MirrorPulse.Core.Host;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class WorkerRestartCoordinatorTests
{
    [TestMethod]
    public async Task CoordinatorLimitsCrashRestartsWithinRollingWindow()
    {
        var coordinator = new WorkerRestartCoordinator(new WorkerRestartPolicy(2, TimeSpan.FromMinutes(1), TimeSpan.Zero));
        var now = DateTimeOffset.UtcNow;

        var first = await coordinator.WaitForRestartAsync(now);
        var second = await coordinator.WaitForRestartAsync(now.AddSeconds(1));
        var blocked = await coordinator.WaitForRestartAsync(now.AddSeconds(2));
        var afterWindow = await coordinator.WaitForRestartAsync(now.AddMinutes(1));

        Assert.IsTrue(first.Allowed);
        Assert.AreEqual(1, first.Attempt);
        Assert.IsTrue(second.Allowed);
        Assert.IsFalse(blocked.Allowed);
        Assert.IsNotNull(blocked.RetryAfter);
        Assert.IsTrue(afterWindow.Allowed);
    }

    [TestMethod]
    public void PolicyRejectsInvalidLimits()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new WorkerRestartPolicy(0, TimeSpan.FromMinutes(1), TimeSpan.Zero));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new WorkerRestartPolicy(1, TimeSpan.Zero, TimeSpan.Zero));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new WorkerRestartPolicy(1, TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(-1)));
    }
}
