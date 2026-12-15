using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Workers;

namespace MirrorPulse.Core.Caching;

/// <summary>Reclaims only positively identified, unlocked session directories.</summary>
public sealed class CacheLeaseCleanupService
{
    private readonly string _rootDirectory;
    internal static ReadOnlySpan<byte> Marker => "MirrorPulse.DisposableCache.v1"u8;

    public CacheLeaseCleanupService(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        _rootDirectory = Path.GetFullPath(rootDirectory);
    }

    internal string PathFor(InstanceId instance, CacheKind kind, Guid id) =>
        Path.Combine(_rootDirectory, instance.Value.ToString("N"), kind switch
        {
            CacheKind.Files => "files",
            CacheKind.Transfers => "transfers",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        }, id.ToString("N"));

    public bool Cleanup(CacheLease lease, CacheCleanupRequest request, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(lease);
        ArgumentNullException.ThrowIfNull(request);
        if (lease.LeaseId != request.LeaseId)
            throw new ArgumentException("The cleanup request belongs to another lease.", nameof(request));
        string expected = PathFor(lease.InstanceId, lease.Kind, lease.LeaseId);
        if (!string.Equals(expected, Path.GetFullPath(lease.Path), StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("The lease path is outside its managed cache location.");
        return (request.Immediate || now >= lease.ExpiresAt) && TryReclaim(expected);
    }

    internal int Recover(InstanceId instance)
    {
        int reclaimed = 0;
        foreach (var kind in new[] { CacheKind.Files, CacheKind.Transfers })
        {
            string directory = Path.GetDirectoryName(PathFor(instance, kind, Guid.Empty))!;
            WorkerPersistentStateDirectory.RequireExistingAncestors(directory);
            if (!Directory.Exists(directory)) continue;
            foreach (string marker in Directory.EnumerateFiles(directory, "*.lease"))
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(marker), "N", out var id) &&
                    id != Guid.Empty && TryReclaim(PathFor(instance, kind, id))) reclaimed++;
        }
        return reclaimed;
    }

    internal bool TryReclaim(string path)
    {
        string marker = path + ".lease";
        try
        {
            WorkerPersistentStateDirectory.RequireExistingAncestors(path);
            if ((File.GetAttributes(marker) & FileAttributes.ReparsePoint) != 0) return false;
            using (var ownership = new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                if (ownership.Length != Marker.Length) return false;
                Span<byte> value = stackalloc byte[Marker.Length];
                ownership.ReadExactly(value);
                if (!value.SequenceEqual(Marker)) return false;
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            }
            File.Delete(marker);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // A live owner or an open file defers reclamation to the next sweep.
            return false;
        }
    }
}
