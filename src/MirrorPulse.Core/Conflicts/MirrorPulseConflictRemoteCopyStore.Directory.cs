using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Workers;

namespace MirrorPulse.Core.Conflicts;

public sealed partial class MirrorPulseConflictRemoteCopyStore
{
    private sealed record TreeEntry(string Path, bool Directory, long Length, string? ObjectId, string Version, string? Sha256);
    private const int TreeLimit = 65536;

    // Both trees and their child proofs are one indivisible private copy. Publishing it
    // never grants permission to acknowledge a directory or remove a child.
    public Task<string> PreserveTreesAsync(Guid command, MirrorPulseConflictRecord conflict, string rootKey,
        string relativePath, CancellationToken token)
    {
        MirrorPulseConflictRemoteSource.ValidatePath(relativePath);
        if (!conflict.IsPending || string.IsNullOrWhiteSpace(rootKey) || string.IsNullOrWhiteSpace(conflict.RemoteRevision))
            throw new InvalidDataException("Two known directory sides are required.");
        return copies.PreserveDecisionAsync(command, conflict, MirrorPulseConflictPreservedSide.Remote,
            stop => BuildArchiveAsync(command, conflict, rootKey, relativePath, stop), token);
    }

    private async ValueTask<Stream> BuildArchiveAsync(Guid command, MirrorPulseConflictRecord conflict, string rootKey,
        string relativePath, CancellationToken token)
    {
        var sync = copies.Paths.SyncRootPath;
        var local = Path.GetFullPath(Path.Combine(sync, conflict.RelativePath));
        if (!SourceDirectoryPathNormalizer.IsWithin(sync, local) || Path.GetRelativePath(sync, local).Replace('\\', '/') != conflict.RelativePath.Replace('\\', '/') ||
            !conflict.RelativePath.Replace('\\', '/').EndsWith("/" + relativePath, StringComparison.Ordinal))
            throw new InvalidDataException("The selected directory lost its original route.");
        var parent = Path.GetDirectoryName(local)!;
        if (!string.Equals(PackagedWorkerPaths.ReadDirectoryPath(parent), parent, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The selected directory parent changed.");
        async Task<string> RequireRemoteDirectoryAsync()
        {
            var root = await ReadMetadataAsync(conflict, rootKey, relativePath, token).ConfigureAwait(false);
            if (root is not { IsDeleted: false, ItemKind: "Directory" } || string.IsNullOrWhiteSpace(root.RemoteId) ||
                root.RemoteRevision != conflict.RemoteRevision)
                throw new InvalidDataException("The selected remote directory is missing or changed.");
            return root.RemoteId;
        }
        var remoteObject = await RequireRemoteDirectoryAsync().ConfigureAwait(false);
        var localTree = await ScanLocalAsync(local, token).ConfigureAwait(false);
        var remoteTree = await ScanRemoteAsync(conflict, rootKey, relativePath, token).ConfigureAwait(false);
        var temp = Path.Combine(copies.Paths.DataRootPath, $".tree-{Guid.NewGuid():N}.tmp");
        var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536,
            FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        try
        {
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            {
                zip.CreateEntry("local/");
                zip.CreateEntry("remote/");
                foreach (var entry in localTree)
                {
                    token.ThrowIfCancellationRequested();
                    if (entry.Directory) { zip.CreateEntry("local/" + entry.Path + "/"); continue; }
                    await using var source = OpenResident(Path.Combine(local, entry.Path));
                    var proof = await CopyAsync(zip, "local/" + entry.Path, source, entry.Length, token).ConfigureAwait(false);
                    if (proof != entry.Sha256) throw new InvalidDataException("A local child changed during preservation.");
                }
                var proofs = new List<TreeEntry>();
                foreach (var entry in remoteTree)
                {
                    token.ThrowIfCancellationRequested();
                    if (entry.Directory)
                    {
                        zip.CreateEntry("remote/" + entry.Path + "/");
                        proofs.Add(entry);
                        continue;
                    }
                    string path = relativePath + "/" + entry.Path;
                    var child = new MirrorPulseConflictRecord(conflict.ConflictId, conflict.InstanceId, conflict.ChangeId, path,
                        conflict.Reason, conflict.VersionComparison, null, entry.Version, conflict.DetectedAt, source: conflict.Source);
                    var selected = new MirrorPulseConflictRemoteSource(1, conflict.InstanceId.ToString(), rootKey,
                        path, entry.ObjectId!, entry.Version, entry.Length);
                    await using var stream = new RemoteStream(this, child, selected);
                    var hash = await CopyAsync(zip, "remote/" + entry.Path, stream, entry.Length, token).ConfigureAwait(false);
                    proofs.Add(entry with { Sha256 = hash });
                }
                if (!remoteTree.AsEnumerable().SequenceEqual(await ScanRemoteAsync(conflict, rootKey, relativePath, token).ConfigureAwait(false)) ||
                    remoteObject != await RequireRemoteDirectoryAsync().ConfigureAwait(false) ||
                    !localTree.AsEnumerable().SequenceEqual(await ScanLocalAsync(local, token).ConfigureAwait(false)))
                    throw new InvalidDataException("A directory changed while saving the two sides.");
                await using var manifest = zip.CreateEntry("manifest.json").Open();
                await JsonSerializer.SerializeAsync(manifest, new
                {
                    Version = 1,
                    CommandId = command,
                    conflict.ConflictId,
                    InstanceId = conflict.InstanceId.ToString(),
                    Root = rootKey,
                    RelativePath = relativePath,
                    RemoteObjectId = remoteObject,
                    conflict.RemoteRevision,
                    Local = localTree,
                    Remote = proofs
                }, cancellationToken: token).ConfigureAwait(false);
            }
            output.Position = 0;
            return output;
        }
        catch { await output.DisposeAsync().ConfigureAwait(false); throw; }
    }

    private static async Task<string> CopyAsync(ZipArchive archive, string name, Stream input, long length, CancellationToken token)
    {
        await using var output = archive.CreateEntry(name, CompressionLevel.NoCompression).Open();
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[65536];
        int count;
        while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            if ((length -= count) < 0) throw new InvalidDataException("A tree member grew.");
            digest.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
        }
        if (length != 0) throw new EndOfStreamException();
        return Convert.ToHexString(digest.GetHashAndReset());
    }

    private static FileStream OpenResident(string path)
    {
        var info = new FileInfo(path);
        if (info.LinkTarget is not null || (info.Attributes & (FileAttributes.Offline | (FileAttributes)0x440000)) != 0)
            throw new IOException("The conflict tree contains an offline or redirected child.");
        var file = File.OpenRead(path);
        try
        {
            if (!string.Equals(PackagedWorkerPaths.ReadPath(file.SafeFileHandle), path, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("A local file no longer belongs to this tree.");
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    private static async Task<TreeEntry[]> ScanLocalAsync(string root, CancellationToken token)
    {
        var queue = new Queue<string>();
        queue.Enqueue(root);
        var tree = new Dictionary<string, TreeEntry>(StringComparer.OrdinalIgnoreCase);
        while (queue.TryDequeue(out var parent))
        {
            token.ThrowIfCancellationRequested();
            if (new DirectoryInfo(parent).LinkTarget is not null) throw new IOException("Cannot preserve a redirected directory.");
            using var retained = PackagedWorkerPaths.RetainDirectory(parent);
            foreach (var item in new DirectoryInfo(parent).EnumerateFileSystemInfos())
            {
                string path = Path.GetRelativePath(root, item.FullName).Replace('\\', '/');
                CheckChild(path, tree);
                bool directory = item is DirectoryInfo;
                string? hash = null;
                long length = 0;
                if (directory) queue.Enqueue(item.FullName);
                else
                {
                    await using var input = OpenResident(item.FullName);
                    length = input.Length;
                    hash = Convert.ToHexString(await SHA256.HashDataAsync(input, token).ConfigureAwait(false));
                }
                tree.Add(path, new(path, directory, length, null, item.LastWriteTimeUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture), hash));
            }
        }
        return tree.Values.OrderBy(entry => entry.Path, StringComparer.Ordinal).ToArray();
    }

    private async Task<TreeEntry[]> ScanRemoteAsync(MirrorPulseConflictRecord conflict, string key, string root, CancellationToken token)
    {
        await RequireRevisionAsync(conflict, key, root, token).ConfigureAwait(false);
        var pending = new Queue<string>();
        pending.Enqueue(root);
        var tree = new Dictionary<string, TreeEntry>(StringComparer.OrdinalIgnoreCase);
        int pages = 0;
        while (pending.TryDequeue(out var parent))
        {
            var cursors = new HashSet<string>(StringComparer.Ordinal);
            ReadOnlyMemory<byte> cursor = default;
            while (true)
            {
                if (++pages > TreeLimit) throw new InvalidDataException("The directory exceeds the preservation page limit.");
                var page = await directories.ReadDirectoryPageAsync(new(conflict.InstanceId, parent, cursor, DirectoryPageSize, key), token).ConfigureAwait(false);
                if (page.Entries.Count > DirectoryPageSize) throw new InvalidDataException("Oversized tree page.");
                foreach (var item in page.Entries)
                {
                    if (item.IsDeleted || !item.RelativePath.StartsWith(parent + "/", StringComparison.Ordinal) ||
                        item.RelativePath.LastIndexOf('/') != parent.Length || string.IsNullOrWhiteSpace(item.RemoteId) ||
                        string.IsNullOrWhiteSpace(item.RemoteRevision) || item.ItemKind is not ("File" or "Directory") ||
                        item.ItemKind == "File" && item.Length is not >= 0)
                        throw new InvalidDataException("The Worker returned an incomplete tree member.");
                    string path = item.RelativePath[(root.Length + 1)..];
                    CheckChild(path, tree);
                    bool directory = item.ItemKind == "Directory";
                    tree.Add(path, new(path, directory, item.Length ?? 0, item.RemoteId, item.RemoteRevision, null));
                    if (directory) pending.Enqueue(item.RelativePath);
                }
                if (page.IsComplete) break;
                cursor = page.ContinuationCursor;
                if (cursor.IsEmpty || cursor.Length > 4096 || !cursors.Add(Convert.ToHexString(cursor.Span)))
                    throw new InvalidDataException("The Worker repeated a tree cursor.");
            }
        }
        await RequireRevisionAsync(conflict, key, root, token).ConfigureAwait(false);
        return tree.Values.OrderBy(entry => entry.Path, StringComparer.Ordinal).ToArray();
    }

    private static void CheckChild(string path, Dictionary<string, TreeEntry> tree)
    {
        MirrorPulseConflictRemoteSource.ValidatePath(path);
        if (tree.Count >= TreeLimit || path.Length > 4096 || tree.ContainsKey(path) ||
            path.Split('/').Any(part => part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new InvalidDataException("The directory has too many, ambiguous or invalid children.");
    }
}
