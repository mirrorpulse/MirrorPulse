using MirrorPulse.Core.Caching;
using MirrorPulse.Core.Contracts;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class CacheLeaseCleanupServiceTests
{
    [TestMethod]
    public void RestartReclaimsOnlyAbandonedSessionsAndNeverTouchesOtherDeploymentsOrUnknownFiles()
    {
        string root = Directory.CreateTempSubdirectory("mp-cache-").FullName;
        try
        {
            var allocator = new CacheDirectoryAllocator(root);
            var cleanup = new CacheLeaseCleanupService(root);
            var instance = InstanceId.New();
            var now = DateTimeOffset.UtcNow;
            using var active = allocator.Allocate(instance, now, TimeSpan.FromMinutes(1));
            using var peer = allocator.Allocate(instance, now, TimeSpan.FromMinutes(1));
            using var other = allocator.Allocate(InstanceId.New(), now, TimeSpan.FromMinutes(1));
            Assert.AreNotEqual(active.Transfers.Path, peer.Transfers.Path);
            var pending = Path.Combine(active.Transfers.Path, "pending.transfer");
            File.WriteAllText(pending, "first");
            string abandoned = cleanup.PathFor(instance, CacheKind.Transfers, Guid.NewGuid());
            Directory.CreateDirectory(abandoned);
            File.WriteAllBytes(abandoned + ".lease", CacheLeaseCleanupService.Marker);
            File.WriteAllText(Path.Combine(abandoned, "partial"), "unfinished");
            string unknown = cleanup.PathFor(instance, CacheKind.Transfers, Guid.NewGuid());
            Directory.CreateDirectory(unknown);
            File.WriteAllText(unknown + ".lease", "unrecognized");
            File.WriteAllText(Path.Combine(root, "preserved"), "conflict");
            Assert.AreEqual(1, cleanup.Recover(instance));
            Assert.IsFalse(Directory.Exists(abandoned));
            Assert.IsTrue(Directory.Exists(unknown));
            Assert.AreEqual(0, cleanup.Recover(instance));
            peer.Dispose();
            Assert.AreEqual("first", File.ReadAllText(pending));
            Assert.AreEqual("conflict", File.ReadAllText(Path.Combine(root, "preserved")));
            Assert.IsTrue(Directory.Exists(other.Transfers.Path));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void QuotaIncludesConcurrentDeploymentsAndReleasesExactlyOnce()
    {
        long free = 1000;
        var budget = new TransferCacheBudget(100, 20, _ => free);
        var session = WorkerSessionId.New();
        var operation = Guid.NewGuid();
        var first = InstanceId.New();
        var second = InstanceId.New();
        using var held = budget.Reserve(first, session, operation, "cache", 60);
        using var peer = budget.Reserve(second, session, operation, "cache", 40);
        Assert.AreEqual("CacheBudgetExceeded", Assert.ThrowsExactly<MirrorPulse.Core.Host.AdapterWorkerOperationException>(() =>
            budget.Reserve(first, WorkerSessionId.New(), operation, "cache", long.MaxValue)).FailureCode);
        held.Dispose();
        held.Dispose();
        free = 65;
        Assert.ThrowsExactly<MirrorPulse.Core.Host.AdapterWorkerOperationException>(() =>
            budget.Reserve(first, session, operation, "cache", 6));
        using var last = budget.Reserve(first, session, operation, "cache", 5);
        Assert.ThrowsExactly<InvalidOperationException>(() => budget.Reserve(first, session, operation, "cache", 0));
    }

    [TestMethod]
    public void ImmediateCleanupCannotRevokeAnActiveSessionEvenAfterExpiry()
    {
        var root = Path.Combine(Path.GetTempPath(), $"mirrorpulse-cleanup-{Guid.NewGuid():N}");
        try
        {
            var now = DateTimeOffset.UtcNow;
            using var allocation = new CacheDirectoryAllocator(root).Allocate(InstanceId.New(), now, TimeSpan.FromMinutes(5));
            File.WriteAllText(Path.Combine(allocation.Transfers.Path, "pending.tmp"), "transfer");
            var request = new CacheCleanupRequest(allocation.Transfers.LeaseId, CacheCleanupReason.LeaseReleased, now, immediate: true);

            var removed = new CacheLeaseCleanupService(root).Cleanup(allocation.Transfers, request, now);

            Assert.IsFalse(removed);
            Assert.IsFalse(new CacheLeaseCleanupService(root).Cleanup(allocation.Transfers, request, now.AddHours(2)));
            Assert.IsTrue(File.Exists(Path.Combine(allocation.Transfers.Path, "pending.tmp")));
            Assert.IsTrue(Directory.Exists(allocation.Files.Path));
            allocation.Dispose();
            Assert.IsFalse(Directory.Exists(allocation.Transfers.Path));
            Assert.IsFalse(Directory.Exists(allocation.Files.Path));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [TestMethod]
    public void CleanupRejectsAnUnmanagedLeasePath()
    {
        var root = Path.Combine(Path.GetTempPath(), $"mirrorpulse-cleanup-{Guid.NewGuid():N}");
        var now = DateTimeOffset.UtcNow;
        var lease = new CacheLease(Guid.NewGuid(), InstanceId.New(), CacheKind.Files, Path.GetTempPath(), now, now.AddMinutes(1), CacheCleanupMode.Immediate);
        var request = new CacheCleanupRequest(lease.LeaseId, CacheCleanupReason.LeaseReleased, now, immediate: true);

        Assert.ThrowsExactly<UnauthorizedAccessException>(() => new CacheLeaseCleanupService(root).Cleanup(lease, request, now));
    }
}
