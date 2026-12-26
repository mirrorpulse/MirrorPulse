using System.Security.Cryptography;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Packaging;
using MirrorPulse.Worker.ProtocolFixture;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class WorkerFixtureInstallation
{
    private static readonly Lazy<DirectoryInfo> Workspace = new(() => Directory.CreateTempSubdirectory("mp-worker-fixtures-"));

    [AssemblyCleanup]
    public static void Cleanup()
    {
        if (Workspace.IsValueCreated)
            Workspace.Value.Delete(recursive: true);
    }

    // Keep mutable test outputs and caches outside the installation being verified.
    internal static InstalledAdapter Create(AdapterManifest manifest, InstallId id, string executable)
    {
        string source = Path.GetDirectoryName(executable)!;
        string directory = Directory.CreateDirectory(Path.Combine(Workspace.Value.FullName, Guid.NewGuid().ToString("N"))).FullName;
        if (executable == Path.ChangeExtension(typeof(ProtocolFixtureMarker).Assembly.Location, ".exe"))
        {
            foreach (string pattern in new[] { "MirrorPulse.Worker.ProtocolFixture.*", "MirrorPulse.Core.dll",
                "MirrorPulse.Adapter.Sdk.dll", "Microsoft.Data.Sqlite.dll", "SQLitePCLRaw.*.dll" })
            {
                foreach (string file in Directory.EnumerateFiles(source, pattern))
                    File.Copy(file, Path.Combine(directory, Path.GetFileName(file)));
            }
        }
        else if (Path.GetFileName(executable) == "invalid-worker.exe")
            File.Copy(executable, Path.Combine(directory, Path.GetFileName(executable)));
        else
            directory = source;

        var files = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Select(path =>
        {
            using var input = File.OpenRead(path);
            return new PackageFileEntry(Path.GetRelativePath(directory, path).Replace('\\', '/'),
                input.Length, new(Convert.ToHexString(SHA256.HashData(input))));
        }).ToArray();
        return new(manifest, id, directory, new(new string('A', 64)), AdapterInstallSource.LocalFile, null,
            true, DateTimeOffset.UtcNow, AdapterLifecycleState.Installed)
        { SignedInventory = PackageManifestHasher.Compute(new(files)) };
    }
}
