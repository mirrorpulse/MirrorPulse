using System.Runtime.Versioning;
using System.Text;
using CfSharp;
using CfSharp.Native;
using MirrorPulse.CloudFiles.CfSharp;
using Windows.Storage.Provider;

namespace MirrorPulse.CfSharp.CrashProbe;

/// <summary>Reads and cleans up only the two exact registrations used by the disposable edition fixture.</summary>
[SupportedOSPlatform("windows10.0.26100")]
internal static class EditionShellRegistrationProbe
{
    internal static int CheckHandlers(string edition, string id, bool expected)
    {
        var (prefix, owner) = edition switch
        {
            "standard" => ("MirrorPulse", "standard"),
            "custom" => ("MirrorPulse.sample-drive", "sample-drive"),
            _ => throw new ArgumentException("Unknown edition fixture.", nameof(edition))
        };
        if (owner != id) return 2;
        string image = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", prefix, "MirrorPulse.App.exe");
        string command = $"\"{image}\" --open \"%1\"";
        using var classes = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes");
        using var protocol = classes?.OpenSubKey($@"mirrorpulse-{id}\shell\open\command");
        using var file = classes?.OpenSubKey($@"{prefix}.Adapter\shell\open\command");
        using var choices = classes?.OpenSubKey(@".mpadapter\OpenWithProgids");
        bool listed = choices?.GetValue($"{prefix}.Adapter") is not null;
        bool link = command.Equals(protocol?.GetValue(null));
        bool handler = command.Equals(file?.GetValue(null));
        Console.WriteLine($"Protocol={link} FileAssociation={handler}");
        return expected ? (link && handler && listed ? 0 : 1) : (protocol is null && file is null && !listed ? 0 : 1);
    }

    internal static int Run(string edition, bool unregister, bool inspectIcon)
    {
        var (prefix, provider) = edition switch
        {
            "standard" => ("MirrorPulse", Guid.Parse("d194eacd-c38c-49df-a238-49871f9c8d1b")),
            "custom" => ("MirrorPulse.sample-drive", Guid.Parse("7e2494ee-f27a-44cd-a564-15dc2eee476e")),
            _ => throw new ArgumentException("Unknown edition fixture.", nameof(edition)),
        };
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), prefix);
        if (!unregister && edition == "standard" && Environment.GetEnvironmentVariable("MIRRORPULSE_TEST_SHELL_PATH") is { } selected)
            path = selected;
        byte[] identity = Encoding.UTF8.GetBytes($"{prefix}/cloud-files/v1");
        var definition = new MirrorPulseSyncRootDefinition(path, "0.1.0", provider, identity);
        MirrorPulseShellRegistrationProfile profile = MirrorPulseShellSyncRootRegistrar.CreateCurrentUserProfile(definition);
        profile = profile with { RegistrationId = string.Concat(prefix, profile.RegistrationId.AsSpan("MirrorPulse".Length)) };
        if (!IsRegistered(profile.RegistrationId))
        {
            if (Directory.Exists(path)) RequireNoCloudRegistration(path);
            Console.WriteLine("Absent");
            return 0;
        }

        // Some Windows builds project an empty provider GUID. The product binds that
        // readback to the independently queried CFAPI registration on this exact path.
        MirrorPulseShellSyncRootRegistrar.RequireMatchingRegistration(profile);
        CloudSyncRootInfo cloud = CloudSyncRoot.Open(path).GetInfo();
        var native = ReadNativeBinding(path);
        if (cloud.FileId == 0 || native.HResult != 0 || native.Bytes != sizeof(long) || native.FileId != cloud.FileId ||
            !string.Equals(cloud.Path, path, StringComparison.OrdinalIgnoreCase) ||
            cloud.ProviderName != MirrorPulseSyncRootRegistrationService.ProviderName || !cloud.SyncRootIdentity.SequenceEqual(identity))
        {
            throw new InvalidDataException("The registered CFAPI root does not match the edition fixture.");
        }

        if (inspectIcon)
        {
            var actual = StorageProviderSyncRootManager.GetSyncRootInformationForId(profile.RegistrationId);
            if (!actual.AllowPinning || string.IsNullOrWhiteSpace(actual.IconResource))
                throw new InvalidDataException("The edition has no Shell icon or pinning support.");
            Console.WriteLine(actual.IconResource);
            return 0;
        }

        if (unregister)
        {
            MirrorPulseSyncRootRegistrationCoordinator.CreateDefault().UnregisterForRemoval(definition, profile);
            if (IsRegistered(profile.RegistrationId)) throw new InvalidDataException("The edition Shell registration remained after cleanup.");
            RequireNoCloudRegistration(path);
        }

        Console.WriteLine(unregister ? "Absent" : "Present");
        return 0;
    }

    private static void RequireNoCloudRegistration(string path)
    {
        const int notUnderSyncRoot = unchecked((int)0x80070186);
        const int noCloudFilesMetadata = unchecked((int)0x80070001);
        var result = ReadNativeBinding(path);
        if (result.HResult is notUnderSyncRoot or noCloudFilesMetadata) return;
        // Query the fixed-size native file ID directly. The standard SDK query
        // cannot distinguish some empty payloads from malformed provider data.
        Console.Error.WriteLine($"Native Cloud Files absence readback {result.HResult:X8}, bytes {result.Bytes}, binding {result.FileId != 0}.");
        throw new InvalidDataException("Windows did not verify the absence of the edition's Cloud Files registration.");
    }

    private static unsafe (int HResult, uint Bytes, long FileId) ReadNativeBinding(string path)
    {
        CfSyncRootBasicInfo info = default;
        uint bytes = 0;
        fixed (char* source = path)
        {
            int result = CfApi.CfGetSyncRootInfoByPath(source, CfSyncRootInfoClass.Basic, &info, (uint)sizeof(CfSyncRootBasicInfo), &bytes);
            return (result, bytes, info.SyncRootFileId);
        }
    }

    private static bool IsRegistered(string id) => StorageProviderSyncRootManager.GetCurrentSyncRoots()
        .Any(root => string.Equals(root.Id, id, StringComparison.Ordinal));
}
