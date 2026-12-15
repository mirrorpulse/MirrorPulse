using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;

namespace MirrorPulse.Core.Caching;

public static class TransferCacheDefaults
{
    public const long MaximumBytes = 32L << 30;
    public const long MinimumFreeBytes = 256L << 20;
}

/// <summary>Reserves staging space before the first upload frame, across all deployments of this Host.</summary>
internal sealed class TransferCacheBudget(long maximumBytes = TransferCacheDefaults.MaximumBytes,
    long minimumFreeBytes = TransferCacheDefaults.MinimumFreeBytes,
    Func<string, long>? readFreeBytes = null)
{
    private readonly HashSet<(InstanceId, WorkerSessionId, Guid)> _live = [];
    private long _reserved;

    public IDisposable Reserve(InstanceId instance, WorkerSessionId session, Guid operation, string path, long length)
    {
        if (length < 0 || operation == Guid.Empty || instance.Value == Guid.Empty || session.Value == Guid.Empty)
            throw new ArgumentException("Invalid transfer reservation.");
        var key = (instance, session, operation);
        lock (_live)
        {
            long available;
            try
            {
                available = readFreeBytes?.Invoke(path) ?? new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw new AdapterWorkerOperationException("CacheUnavailable");
            }
            if (length > maximumBytes - _reserved || available < minimumFreeBytes ||
                available - minimumFreeBytes < _reserved || length > available - minimumFreeBytes - _reserved)
                throw new AdapterWorkerOperationException("CacheBudgetExceeded");
            if (!_live.Add(key)) throw new InvalidOperationException("The transfer already owns a reservation.");
            _reserved += length;
            return new Reservation(this, key, length);
        }
    }

    private sealed class Reservation(TransferCacheBudget budget, (InstanceId, WorkerSessionId, Guid) key, long length) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            lock (budget._live)
                if (budget._live.Remove(key)) budget._reserved -= length;
        }
    }
}
