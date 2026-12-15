using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Workers;

namespace MirrorPulse.Core.Caching;

/// <summary>Owns disposable per-session paths. Durable Worker state never lives here.</summary>
public sealed class CacheDirectoryAllocator
{
    private readonly string _root;

    public CacheDirectoryAllocator(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        _root = Path.GetFullPath(rootDirectory);
        WorkerPersistentStateDirectory.RequireExistingAncestors(_root);
    }

    public CacheDirectoryAllocation Allocate(InstanceId instanceId, DateTimeOffset acquiredAt, TimeSpan leaseDuration) =>
        Allocate(instanceId, WorkerSessionId.New(), acquiredAt, leaseDuration);

    internal CacheDirectoryAllocation Allocate(InstanceId instance, WorkerSessionId session,
        DateTimeOffset acquiredAt, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero || session.Value == Guid.Empty || instance.Value == Guid.Empty)
            throw new ArgumentOutOfRangeException(nameof(duration));
        DateTimeOffset expires = acquiredAt.Add(duration);
        var cleanup = new CacheLeaseCleanupService(_root);
        CacheLease Create(CacheKind kind, Guid id) => new(id, instance, kind,
            cleanup.PathFor(instance, kind, id), acquiredAt, expires, CacheCleanupMode.Immediate);
        var files = Create(CacheKind.Files, Guid.NewGuid());
        var transfers = Create(CacheKind.Transfers, session.Value);
        var first = Open(files);
        try { return new(cleanup, files, transfers, first, Open(transfers)); }
        catch
        {
            first.Dispose();
            cleanup.TryReclaim(files.Path);
            throw;
        }
    }

    private static FileStream Open(CacheLease lease)
    {
        WorkerPersistentStateDirectory.RequireExistingAncestors(lease.Path);
        Directory.CreateDirectory(Path.GetDirectoryName(lease.Path)!);
        var owner = new FileStream(lease.Path + ".lease", FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        try
        {
            if (Directory.Exists(lease.Path)) throw new IOException("Cache session already exists.");
            Directory.CreateDirectory(lease.Path);
            WorkerPersistentStateDirectory.RequireExistingAncestors(lease.Path);
            owner.Write(CacheLeaseCleanupService.Marker);
            owner.Flush(true);
            return owner;
        }
        catch
        {
            owner.Dispose();
            throw;
        }
    }
}

public sealed class CacheDirectoryAllocation : IDisposable
{
    private readonly CacheLeaseCleanupService _cleanup;
    private FileStream? _files;
    private FileStream? _transfers;

    internal CacheDirectoryAllocation(CacheLeaseCleanupService cleanup, CacheLease files, CacheLease transfers,
        FileStream fileOwner, FileStream transferOwner)
    {
        _cleanup = cleanup;
        Files = files;
        Transfers = transfers;
        _files = fileOwner;
        _transfers = transferOwner;
    }

    public CacheLease Files { get; }
    public CacheLease Transfers { get; }

    public IReadOnlyList<CacheCleanupRequest> Release(DateTimeOffset requestedAt, CacheCleanupReason reason = CacheCleanupReason.LeaseReleased)
    {
        var released = new List<CacheCleanupRequest>(2);
        void ReleaseOne(ref FileStream? owner, CacheLease lease)
        {
            if (Interlocked.Exchange(ref owner, null) is not { } file) return;
            file.Dispose();
            var request = new CacheCleanupRequest(lease.LeaseId, reason, requestedAt, immediate: true);
            released.Add(request);
            _cleanup.Cleanup(lease, request, requestedAt);
        }
        ReleaseOne(ref _files, Files);
        ReleaseOne(ref _transfers, Transfers);
        return released.AsReadOnly();
    }

    public void Dispose() => Release(DateTimeOffset.UtcNow);
}
