using System.Security.Cryptography;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Workers;

namespace MirrorPulse.Core.Conflicts;

public sealed partial class MirrorPulseConflictCopyStore
{
    public async Task<(string Path, MirrorPulseConflictCopyManifest Manifest)?> DescribeAsync(MirrorPulseConflictRecord conflict,
        MirrorPulseConflictPreservedSide side, Guid? scope, CancellationToken token)
    {
        var path = Path.Combine(MirrorPulseConflictDirectory.GetPath(_paths, conflict.InstanceId),
            side.ToString().ToLowerInvariant(), scope?.ToString("D") ?? string.Empty, MirrorPulseConflictFileName.Create(conflict));
        if (!File.Exists(path) || !File.Exists(path + ".manifest.json")) return null;
        try
        {
            EnsureNoReparsePoints(_paths.DataRootPath, path + ".manifest.json");
            var manifest = await ReadManifestAsync(path + ".manifest.json", token).ConfigureAwait(false);
            await VerifyAsync(conflict, side, scope, manifest.RemoteSource, path, manifest, "complete", token).ConfigureAwait(false);
            return (path, manifest);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    public void ValidateExportPath(string destination)
    {
        if (string.IsNullOrWhiteSpace(destination) || destination.Length is < 4 or > 2048 ||
            !char.IsAsciiLetter(destination[0]) || destination[1] != ':' || destination[2] != '\\' ||
            destination != Path.GetFullPath(destination) ||
            destination[3..].Split('\\').Any(part => part.Length == 0 || part.EndsWith('.') ||
                part.EndsWith(' ') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                IsReservedName(part.Split('.')[0].TrimEnd().ToUpperInvariant())))
            throw new ArgumentException("Choose a canonical local file path.");
        var parent = Path.GetDirectoryName(destination)!;
        RejectOverlap(_paths.SyncRootPath);
        RejectOverlap(_paths.DataRootPath);
        if (new DriveInfo(destination[..3]).DriveType != DriveType.Fixed)
            throw new ArgumentException("Choose a local fixed disk.");
        EnsureNoReparsePoints(destination[..3], parent);
        foreach (var root in new[] { _paths.SyncRootPath, _paths.DataRootPath })
            if (Directory.Exists(root)) RejectOverlap(PackagedWorkerPaths.ReadDirectoryPath(root));
        if (Directory.Exists(destination)) throw new ArgumentException("Choose a file, not a directory.");

        void RejectOverlap(string root)
        {
            if (SourceDirectoryPathNormalizer.IsWithin(root, destination) || SourceDirectoryPathNormalizer.IsWithin(destination, root))
                throw new ArgumentException("The destination overlaps protected storage.");
        }

        static bool IsReservedName(string name) => name is "AUX" or "PRN" or "CON" or "NUL" or "CONIN$" or "CONOUT$" ||
            name.Length == 4 && (name.StartsWith("COM", StringComparison.Ordinal) || name.StartsWith("LPT", StringComparison.Ordinal)) &&
            "0123456789\u00b9\u00b2\u00b3".Contains(name[3]);
    }

    // Only export from a committed private copy. Never overwrite a file, including on recovery.
    public async Task ExportAsync(MirrorPulseConflictRecord conflict, MirrorPulseConflictPreservedSide side,
        string privatePath, string destination, CancellationToken token)
    {
        ValidateExportPath(destination);
        EnsureNoReparsePoints(_paths.DataRootPath, privatePath);
        EnsureNoReparsePoints(_paths.DataRootPath, privatePath + ".manifest.json");
        var manifest = await ReadManifestAsync(privatePath + ".manifest.json", token).ConfigureAwait(false);
        ValidateIdentity(conflict, side, manifest.RemoteDecisionId, manifest.RemoteSource, manifest);
        if (manifest.State != "complete" || manifest.Sha256 is not { Length: 64 })
            throw new InvalidDataException("A complete private copy is required.");
        using var parents = new DirectoryRetention();
        string current = destination[..3];
        foreach (string part in Path.GetDirectoryName(destination)![3..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            parents.Handles.Add(PackagedWorkerPaths.RetainDirectory(current));
        }
        ValidateExportPath(destination);
        if (!File.Exists(destination))
        {
            string stage = Path.Combine(current, $".mp-{Guid.NewGuid():N}.tmp");
            await using var input = File.OpenRead(privatePath);
            await using var output = new FileStream(stage, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Delete, 65536,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            try
            {
                await input.CopyToAsync(output, token).ConfigureAwait(false);
                output.Flush(true);
                output.Position = 0;
                await VerifyBytesAsync(output).ConfigureAwait(false);
                File.Move(stage, destination, false);
            }
            catch { File.Delete(stage); throw; }
        }
        EnsureNoReparsePoints(destination[..3], destination);
        await using var result = File.OpenRead(destination);
        if (!string.Equals(PackagedWorkerPaths.ReadPath(result.SafeFileHandle), destination, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The saved copy has an unexpected path.");
        await VerifyBytesAsync(result).ConfigureAwait(false);

        async Task VerifyBytesAsync(Stream stream)
        {
            if (stream.Length != manifest.Length ||
                Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)) != manifest.Sha256)
                throw new InvalidDataException("The selected file differs from the preserved copy.");
        }
    }

    private sealed class DirectoryRetention : IDisposable
    {
        internal List<IDisposable> Handles { get; } = [];
        public void Dispose()
        {
            foreach (var handle in Handles) handle.Dispose();
        }
    }
}
