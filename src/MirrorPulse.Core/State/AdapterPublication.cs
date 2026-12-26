using MirrorPulse.Core.Contracts;

namespace MirrorPulse.Core.State;

// This lease spans extraction, rename and the SQLite commit. Its name contains no
// caller-supplied paths. Only the catalog determines whether a payload is live.
internal sealed class AdapterPublication(string rootDirectory) : IDisposable
{
    private const string Prefix = ".publishing-";
    private FileStream? _lease;
    internal Guid Id { get; } = Guid.NewGuid();

    internal Guid Begin()
    {
        string root = rootDirectory;
        Directory.CreateDirectory(root);
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Cannot publish into a redirected installation directory.");
        _lease = new FileStream(Path.Combine(root, Prefix + Id.ToString("N")), FileMode.CreateNew,
            FileAccess.Write, FileShare.None);
        try
        {
            _lease.Write(Id.ToByteArray());
            _lease.Flush(flushToDisk: true);
            return Id;
        }
        catch
        {
            _lease.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (_lease is null) return;
        _lease.Dispose();
        // A leftover marker after a successful commit is harmless on restart.
        try { File.Delete(_lease.Name); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static int Recover(string root, IEnumerable<InstalledAdapter> installations, CancellationToken token)
    {
        root = Path.GetFullPath(root);
        if (!Directory.Exists(root)) return 0;
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Cannot recover through a redirected installation directory.");
        var live = installations.Select(item => Path.GetFullPath(item.InstallationDirectory))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        int pending = 0;
        foreach (string marker in Directory.EnumerateFiles(root, Prefix + "*"))
        {
            token.ThrowIfCancellationRequested();
            string leaf = Path.GetFileName(marker)[Prefix.Length..];
            if (!Guid.TryParseExact(leaf, "N", out var id) || id == Guid.Empty || leaf != id.ToString("N")) continue;
            try
            {
                if ((File.GetAttributes(marker) & FileAttributes.ReparsePoint) != 0) continue;
                using (var lease = new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    if (lease.Length != 16) continue;
                    byte[] bytes = new byte[16];
                    lease.ReadExactly(bytes);
                    if (new Guid(bytes) != id) continue;
                    // Partial trees cannot be authenticated. Keep their bytes out of
                    // the install namespace without deleting any unverified files.
                    foreach (var name in new[] { ".staging-" + leaf, leaf })
                    {
                        string path = Path.Combine(root, name);
                        if (live.Contains(path) || !Directory.Exists(path)) continue;
                        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                            throw new IOException("Cannot recover a redirected publication.");
                        Directory.Move(path, Path.Combine(root, ".interrupted-" + name));
                    }
                }
                File.Delete(marker);
            }
            catch (IOException) { pending++; }
            catch (UnauthorizedAccessException) { pending++; }
        }
        return pending;
    }
}
