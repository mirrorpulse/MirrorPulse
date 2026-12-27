using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using MirrorPulse.CloudFiles.CfSharp;
using MirrorPulse.Core;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;
using Windows.Storage.Provider;

namespace MirrorPulse.Host;

// Select only before the first Host session. The catalog never moves when a drive disappears.
internal static class DesktopSyncLocation
{
    private sealed record Binding(string Path, Guid Provider, ulong Volume, Guid DirectoryId);

    internal static string Resolve(MirrorPulseEdition edition, string? requested = null)
    {
        using var gate = new Mutex(false, "MirrorPulse-SelectSyncLocation",
            new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = false });
        try
        {
            if (!gate.WaitOne(TimeSpan.FromSeconds(10))) throw new IOException("Another edition is choosing its location.");
        }
        catch (AbandonedMutexException) { }
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(edition.UserRegistryKey);
            if (key.GetValue("SyncLocation") is { } saved)
            {
                var existing = Decode(saved);
                if (requested is not null && !string.Equals(existing.Path, SourceDirectoryPathNormalizer.Normalize(requested),
                    StringComparison.OrdinalIgnoreCase))
                    throw new IOException("A location is already bound to this edition.");
                if (Inspect(edition, existing.Path, false) != existing)
                    throw new IOException("Reconnect the original sync directory and drive.");
                return existing.Path;
            }

            using var lease = MirrorPulseHostLease.CreateDefault();
            if (!lease.TryAcquire(TimeSpan.Zero)) throw new IOException("An existing Host owns this edition.");
            if (Directory.Exists(Path.Combine(edition.DataDirectory, "state")))
                throw new IOException("Recover the existing edition's location before continuing.");
            string path = SourceDirectoryPathNormalizer.Normalize(requested ??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), edition.IdentityPrefix));
            var binding = Inspect(edition, path, true);
            key.SetValue("SyncLocation", JsonSerializer.Serialize(binding), RegistryValueKind.String);
            return path;
        }
        finally { gate.ReleaseMutex(); }
    }

    internal static void VerifyRemoval(MirrorPulseEdition edition)
    {
        // Installer actions must never unregister an active or unverified root. The explicit
        // maintenance command already drains uploads, proves replicas and retires the session.
        using var lease = MirrorPulseHostLease.CreateDefault();
        if (!lease.TryAcquire(TimeSpan.FromSeconds(5))) throw new IOException("Stop synchronization before removal.");
        using var user = WindowsIdentity.GetCurrent();
        string id = MirrorPulseShellSyncRootRegistrar.CreateRegistrationId(user.User!.Value);
        if (StorageProviderSyncRootManager.GetCurrentSyncRoots().Any(root =>
            root.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Disconnect this edition in Settings before removal.");
        using var key = Registry.CurrentUser.OpenSubKey(edition.UserRegistryKey);
        if (key?.GetValue("SyncLocation") is { } value)
        {
            var binding = Decode(value);
            if (Inspect(edition, binding.Path, false) != binding ||
                new CfSharpMirrorPulseCloudRootRegistry().HasRegistration(binding.Path))
                throw new IOException("Verify the original folder and disconnect this edition.");
        }
        else if (Directory.Exists(Path.Combine(edition.DataDirectory, "state")))
            throw new IOException("Missing location for an existing catalog.");
        EditionStartup.RemoveOwnedEntry();
    }

    private static Binding Decode(object value) =>
        value is string json && JsonSerializer.Deserialize<Binding>(json) is { } result &&
        result.DirectoryId != Guid.Empty && result.Provider != Guid.Empty && Path.IsPathFullyQualified(result.Path)
            ? result : throw new InvalidDataException("Invalid sync directory binding.");

    private static Binding Inspect(MirrorPulseEdition edition, string path, bool initial)
    {
        var directory = new DirectoryInfo(path);
        if (directory.Parent is null || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            path.AsSpan(2).Contains(':') || path.Split('\\').Any(segment => segment.EndsWith('.') || segment.EndsWith(' ')) ||
            !string.Equals(new DriveInfo(directory.Root.FullName).DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a local NTFS directory.");
        RejectOverlap(path, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        using var editions = Registry.CurrentUser.OpenSubKey(@"Software\MirrorPulse\Editions");
        foreach (string other in editions?.GetSubKeyNames() ?? [])
        {
            if (string.Equals(edition.Id, other, StringComparison.OrdinalIgnoreCase)) continue;
            using var otherKey = editions!.OpenSubKey(other);
            if (otherKey?.GetValue("SyncLocation") is { } saved)
            {
                var previous = Decode(saved);
                if (previous.Provider == edition.ProviderId) throw new IOException("The provider belongs to another edition.");
                RejectOverlap(path, previous.Path);
            }
        }
        using var user = WindowsIdentity.GetCurrent();
        foreach (var root in StorageProviderSyncRootManager.GetCurrentSyncRoots())
        {
            if (root.Path?.Path is not { Length: > 0 } registered) continue;
            if (!initial && string.Equals(path, registered, StringComparison.OrdinalIgnoreCase) &&
                root.Id.Equals($"{edition.IdentityPrefix}!{user.User?.Value}!Default", StringComparison.OrdinalIgnoreCase))
                continue;
            RejectOverlap(path, registered);
        }
        for (var ancestor = directory.Parent; ancestor is not null; ancestor = ancestor.Parent)
            if (!ancestor.Exists || ancestor.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("The parent must exist and cannot redirect to another location.");
        if (initial && !directory.Exists)
        {
            // Elevated desktop accounts can default new directories to the Administrators group.
            // Set only the owner at creation. Never take ownership of an existing folder.
            CreateOwnedDirectoryAsync(directory).GetAwaiter().GetResult();
            directory.Refresh();
        }
        if (!directory.Exists || directory.LinkTarget is not null || (initial &&
            (directory.Attributes.HasFlag(FileAttributes.ReparsePoint) || directory.EnumerateFileSystemInfos().Any())))
            throw new IOException("Choose an empty directory or reconnect the original location.");
        if (!Equals(directory.GetAccessControl().GetOwner(typeof(SecurityIdentifier)), user.User))
            throw new IOException("The sync directory must belong to this Windows account.");
        using var handle = CreateFileW(path, 0x80, FileShare.ReadWrite | FileShare.Delete, 0, FileMode.Open, 0x02200000, 0);
        if (handle.IsInvalid || !GetFileInformationByHandleEx(handle, 18, out var id, (uint)Marshal.SizeOf<FileIdentity>()) ||
            id.FileId == Guid.Empty) throw new IOException("Unable to verify the sync directory identity.");
        return new(path, edition.ProviderId, id.Volume, id.FileId);
    }

    private static async Task CreateOwnedDirectoryAsync(DirectoryInfo directory)
    {
        // Let NTFS inherit permissions from the parent. A new DirectorySecurity
        // containing only an owner also supplies an empty access list.
        await using var session = new MirrorPulseNamespaceExecutionSession();
        await session.RunNamespaceOperationAsync(() =>
        {
            directory.Create();
            return Task.CompletedTask;
        }).ConfigureAwait(false);
    }

    private static void RejectOverlap(string path, string other)
    {
        if (SourceDirectoryPathNormalizer.IsWithin(path, other) || SourceDirectoryPathNormalizer.IsWithin(other, path))
            throw new IOException("The selected location overlaps another root or private data.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdentity
    {
        internal ulong Volume;
        internal Guid FileId;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint attributes,
        FileMode creation, uint flags, nint template);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out FileIdentity identity, uint length);
}
