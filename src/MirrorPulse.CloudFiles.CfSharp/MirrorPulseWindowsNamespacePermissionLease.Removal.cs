using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace MirrorPulse.CloudFiles.CfSharp;

internal sealed record DetachedMember(string RelativePath, ulong Volume, Guid FileId, bool IsDirectory, string? Sha256);

public sealed partial class MirrorPulseWindowsNamespacePermissionLease
{
    /// <summary>Inspect the ordinary tree after unregistration without following links or recalling offline data.</summary>
    internal static async Task<IReadOnlyList<DetachedMember>> InspectDetachedTreeAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string volume = Path.GetPathRoot(root) ?? throw new InvalidDataException("Missing sync volume.");
        if (volume.Length != 3 || volume[1] != ':' || root.Length <= volume.Length)
            throw new InvalidDataException("Expected a directory below a local volume.");
        var ancestors = new List<SafeFileHandle>();
        var result = new List<DetachedMember>();
        try
        {
            string current = volume;
            foreach (string part in root[volume.Length..].Split(Path.DirectorySeparatorChar))
            {
                token.ThrowIfCancellationRequested();
                var parent = Open(current, target: false);
                ancestors.Add(parent);
                if (!RequireOrdinary(parent)) throw new InvalidDataException("A sync ancestor changed kind.");
                current = Path.Combine(current, part);
            }
            await VisitAsync(current, "").ConfigureAwait(false);
            return result;
        }
        finally
        {
            for (int i = ancestors.Count - 1; i >= 0; i--) ancestors[i].Dispose();
        }

        async Task VisitAsync(string full, string relative)
        {
            token.ThrowIfCancellationRequested();
            using var handle = Open(full, target: false);
            bool directory = RequireOrdinary(handle);
            if (!GetFileInformationByHandleEx(handle, FileIdInformation, out FileIdInfo id, (uint)Marshal.SizeOf<FileIdInfo>()))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            if (id.FileId == Guid.Empty || relative.Length == 0 && !directory)
                throw new InvalidDataException("Invalid detached root or member identity.");
            if (directory)
            {
                result.Add(new(relative, id.VolumeSerialNumber, id.FileId, true, null));
                string[] names = Names(full);
                foreach (string name in names)
                    await VisitAsync(Path.Combine(full, name), relative.Length == 0 ? name : relative + "/" + name).ConfigureAwait(false);
                if (!names.SequenceEqual(Names(full), StringComparer.Ordinal))
                    throw new IOException("The detached namespace changed during inspection.");
            }
            else
            {
                // Reopen without write or delete sharing, then verify the same physical
                // file again before hashing. Never follow a link introduced by a race.
                using var read = CreateFile(full, ReadDataOrListDirectory | ReadAttributesAccess, ShareRead,
                    nint.Zero, OpenExisting, OpenReparsePoint | OpenNoRecall, nint.Zero);
                if (read.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
                if (RequireOrdinary(read)) throw new IOException("The detached file changed kind.");
                RequireRetainedObject(read, new(id.VolumeSerialNumber, result[0].FileId, id.FileId));
                using var stream = new FileStream(read, FileAccess.Read);
                string hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
                result.Add(new(relative, id.VolumeSerialNumber, id.FileId, false, hash));
            }
            ValidateRetainedHandle(handle);
            if (RequireOrdinary(handle) != directory) throw new IOException("The detached object changed kind.");
        }

        static string[] Names(string folder) => Directory.EnumerateFileSystemEntries(folder)
            .Select(entry => Path.GetFileName(entry)).Order(StringComparer.Ordinal).ToArray();

        static bool RequireOrdinary(SafeFileHandle handle)
        {
            var info = ReadAttributes(handle);
            if ((info.Attributes & (ReparseAttribute | (uint)FileAttributes.Offline)) != 0 || info.Tag != 0)
                throw new InvalidDataException("A link or Cloud Files object remains in the detached tree.");
            return (info.Attributes & DirectoryAttribute) != 0;
        }
    }
}
