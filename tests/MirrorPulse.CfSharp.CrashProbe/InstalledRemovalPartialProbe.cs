using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CfSharp;
using MirrorPulse.CloudFiles.CfSharp;
using MirrorPulse.Core.Configuration;

namespace MirrorPulse.CfSharp.CrashProbe;

[SupportedOSPlatform("windows10.0.26100")]
internal static class InstalledRemovalPartialProbe
{
    internal static async Task<int> RunAsync(string fixtureDirectory, bool inspectOnly)
    {
        const string prefix = "mp-editions-";
        const string edition = "MirrorPulse.sample-drive";
        string scratch = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fixtureDirectory));
        string name = Path.GetFileName(scratch);
        if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            !string.Equals(Path.GetDirectoryName(scratch), Path.TrimEndingDirectorySeparator(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) ||
            !name.StartsWith(prefix, StringComparison.Ordinal) || name.Length != prefix.Length + 12 ||
            !name[prefix.Length..].All(char.IsAsciiHexDigitLower) || File.GetAttributes(scratch).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Expected the disposable installed edition fixture.");

        using var visibility = new CliFixturePlaceholderVisibility();
        string source = Path.Combine(scratch, inspectOnly ? "disconnected-source" : "direct-source", "notes.txt");
        if (File.GetAttributes(Path.GetDirectoryName(source)!).HasFlag(FileAttributes.ReparsePoint) ||
            File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("The fixture source was redirected.");
        string sync = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), edition);
        var root = CloudSyncRoot.Open(sync).GetInfo();
        if (root.ProviderName != MirrorPulseSyncRootRegistrationService.ProviderName || root.HydrationPolicy != CloudHydrationPolicy.Full ||
            !root.SyncRootIdentity.SequenceEqual(Encoding.UTF8.GetBytes(edition + "/cloud-files/v1")))
            throw new InvalidDataException("Expected the installed edition's original Full hydration registration.");

        var paths = new MirrorPulseStoragePaths(sync, Path.Combine(scratch, "partial-probe"));
        await using var fs = new MirrorPulseCloudFileSystemBuilder(paths)
            .WithContentProvider(MirrorPulseDemandProvider.CreateWithoutAdapters(sync)).Build();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        await fs.StartAsync(token);
        var file = fs.GetFile("Direct Local folder/notes.txt");
        var before = await file.InspectAsync(token);
        int pageSize = Environment.SystemPageSize;
        if (before.LocalBinding is null || before.Length != new FileInfo(source).Length || before.Length <= pageSize)
            throw new InvalidDataException("Expected the original fixture and exact remote length.");
        if (!inspectOnly)
        {
            if (before.ContentAvailability != CloudContentAvailability.OnlineOnly)
                throw new InvalidDataException("Expected the original online fixture.");
            await using var input = File.OpenRead(source);
            byte[] firstPage = new byte[pageSize];
            await input.ReadExactlyAsync(firstPage, token);
            await using var lease = await file.AcquireLeaseAsync(new CloudItemLeaseOptions
            { Access = CloudItemLeaseAccess.Read | CloudItemLeaseAccess.Write, Foreground = true }, token);
            await using var transfer = await lease.BeginTransferAsync(cancellationToken: token);
            await transfer.TransferDataAsync(0, firstPage, token);
        }

        var partial = inspectOnly ? before : await file.InspectAsync(token);
        if (partial.LocalBinding != before.LocalBinding || partial.ContentAvailability != CloudContentAvailability.PartiallyAvailable ||
            !partial.IsPlaceholder || partial.OnDiskDataSize != pageSize || partial.ModifiedDataSize != 0)
            throw new InvalidDataException("Windows did not retain one clean partial range on the original file.");
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            binding = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(partial.LocalBinding))),
            identity = Convert.ToHexString(SHA256.HashData(partial.PlaceholderIdentity.Span)),
            bytes = partial.OnDiskDataSize,
            length = partial.Length,
            partial = true
        }));
        return 0;
    }
}
