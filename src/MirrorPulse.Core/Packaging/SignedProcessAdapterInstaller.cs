using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using MirrorPulse.Adapter.Sdk;
using MirrorPulse.Core.Contracts;

namespace MirrorPulse.Core.Packaging;

public sealed record SignedProcessAdapterInstallation(
    string InstallationDirectory,
    string ExecutablePath,
    AdapterManifest Manifest,
    Sha256Digest PackageSha256)
{
    public Sha256Digest SignedInventory { get; init; }
    public string AdapterId => Manifest.AdapterId.ToString();
    public string Version => Manifest.Version;
}

/// <summary>
/// Verifies every package byte before publishing an executable payload into the user install directory.
/// </summary>
public static class SignedProcessAdapterInstaller
{
    // Recheck the installed tree against the inventory authenticated at install.
    // For older receipts, the original package hash pins the previously verified archive.
    internal static async Task VerifyInstalledAsync(InstalledAdapter package, CancellationToken token)
    {
        if (!package.IsSigned) throw new InvalidDataException("An unsigned Adapter cannot be selected.");
        Sha256Digest trusted = package.SignedInventory ?? await ReadOriginalInventoryAsync(package, token).ConfigureAwait(false);
        var files = new List<PackageFileEntry>();
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(package.InstallationDirectory));
        long bytes = 0;
        int count = 0;
        while (pending.TryPop(out var parent))
        {
            if ((parent.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("The installed Adapter directory is redirected.");
            foreach (var child in parent.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if (++count > 16384 || (child.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("The installed Adapter tree is invalid.");
                if (child is DirectoryInfo directory) { pending.Push(directory); continue; }
                await using var stream = File.OpenRead(child.FullName);
                if (stream.Length > MaximumUncompressedBytes - bytes || files.Count == 4096)
                    throw new InvalidDataException("The installed Adapter exceeds its inventory.");
                bytes += stream.Length;
                string relative = Path.GetRelativePath(package.InstallationDirectory, child.FullName).Replace(Path.DirectorySeparatorChar, '/');
                files.Add(new(relative, stream.Length, new(Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)))));
            }
        }
        if (PackageManifestHasher.Compute(new(files)) != trusted)
            throw new InvalidDataException("The installed Adapter files no longer match the signed inventory.");
    }

    private static async Task<Sha256Digest> ReadOriginalInventoryAsync(InstalledAdapter package, CancellationToken token)
    {
        string? source = package.Source switch
        {
            AdapterInstallSource.EditionBundle => Path.Combine(AppContext.BaseDirectory, "edition-adapters", $"adapter.{package.AdapterId}.mpadapter"),
            AdapterInstallSource.LocalFile when package.SourceReference is { } path && Path.IsPathFullyQualified(path) => path,
            _ => null,
        };
        if (source is null || !File.Exists(source))
            throw new InvalidDataException("This older installation requires the original signed package before switching.");
        await using var input = File.OpenRead(source);
        if (Convert.ToHexString(await SHA256.HashDataAsync(input, token).ConfigureAwait(false)) != package.PackageSha256.Hexadecimal)
            throw new InvalidDataException("The original signed Adapter package has changed.");
        input.Position = 0;
        using var archive = new ZipArchive(input, ZipArchiveMode.Read);
        var files = new List<PackageFileEntry>();
        foreach (var entry in archive.Entries.Where(item => item.FullName != EmbeddedSignaturePath))
        {
            await using var content = entry.Open();
            files.Add(new(entry.FullName, entry.Length, new(Convert.ToHexString(await SHA256.HashDataAsync(content, token).ConfigureAwait(false)))));
        }
        return PackageManifestHasher.Compute(new(files));
    }

    private const long MaximumUncompressedBytes = 2L * 1024 * 1024 * 1024;
    public const string EmbeddedSignaturePath = "META-INF/mirrorpulse/signature.json";

    private static async Task<JsonDocument> ReadSignatureAsync(Stream stream, CancellationToken token, long? length = null)
    {
        await using (stream.ConfigureAwait(false))
        {
            long size = length ?? stream.Length;
            if (size > 1024 * 1024)
                throw new InvalidDataException("The Adapter signature is too large.");
            byte[] bytes = new byte[size];
            await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            if (stream.ReadByte() != -1)
                throw new InvalidDataException("The Adapter signature length is inconsistent.");
            try
            {
                return JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException("The Adapter signature is malformed.", exception);
            }
        }
    }

    public static Task<SignedProcessAdapterInstallation> InstallAsync(
        string packagePath,
        string signaturePath,
        string installationRoot,
        string runtimeIdentifier,
        RSA trustedKey,
        string trustedSigner,
        CancellationToken cancellationToken = default) => InstallAsync(packagePath, signaturePath, installationRoot,
            runtimeIdentifier, trustedKey, trustedSigner, expectedIdentity: null, cancellationToken);

    internal static async Task<SignedProcessAdapterInstallation> InstallAsync(
        string packagePath, string signaturePath, string installationRoot, string runtimeIdentifier,
        RSA trustedKey, string trustedSigner, AdapterPackageIdentity? expectedIdentity,
        CancellationToken cancellationToken, Func<Guid>? beginPublication = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(signaturePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(installationRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeIdentifier);
        ArgumentNullException.ThrowIfNull(trustedKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(trustedSigner);
        if (runtimeIdentifier is not ("win-x64" or "win-arm64"))
        {
            throw new PlatformNotSupportedException("The Adapter runtime is unsupported.");
        }

        await using var packageStream = File.OpenRead(packagePath);
        using var archive = new ZipArchive(packageStream, ZipArchiveMode.Read, leaveOpen: true);
        var verified = await VerifyAsync(packageStream, archive, signaturePath, runtimeIdentifier, trustedKey,
            trustedSigner, expectedIdentity, cancellationToken).ConfigureAwait(false);
        return await PublishAsync(archive, verified, installationRoot, runtimeIdentifier, cancellationToken, beginPublication?.Invoke()).ConfigureAwait(false);
    }

    internal sealed record VerifiedPackage(AdapterManifest Manifest, string Signer, Sha256Digest Digest, Sha256Digest Inventory);

    internal static async Task<VerifiedPackage> VerifyAsync(FileStream packageStream, ZipArchive archive,
        string signaturePath, string runtimeIdentifier, RSA trustedKey, string? trustedSigner,
        AdapterPackageIdentity? expectedIdentity, CancellationToken cancellationToken)
    {
        ZipArchiveEntry[] embeddedSignatures = archive.Entries
            .Where(entry => entry.FullName == EmbeddedSignaturePath).ToArray();
        if (embeddedSignatures.Length > 1 || embeddedSignatures.Any(entry => entry.Length > 1024 * 1024))
        {
            throw new InvalidDataException("The embedded Adapter signature is duplicated or too large.");
        }

        ZipArchiveEntry? embeddedSignature = embeddedSignatures.SingleOrDefault();
        using JsonDocument? detached = embeddedSignature is null || File.Exists(signaturePath)
            ? await ReadSignatureAsync(File.OpenRead(signaturePath), cancellationToken).ConfigureAwait(false)
            : null;
        using JsonDocument? embedded = embeddedSignature is null ? null
            : await ReadSignatureAsync(embeddedSignature.Open(), cancellationToken, embeddedSignature.Length).ConfigureAwait(false);
        if (embedded is not null && detached is not null && !JsonElement.DeepEquals(embedded.RootElement, detached.RootElement))
            throw new InvalidDataException("The embedded and detached Adapter signatures disagree.");
        JsonDocument metadata = embedded ?? detached!;
        JsonElement root = metadata.RootElement;
        string algorithm = root.GetProperty("algorithm").GetString() ?? string.Empty;
        string signer = root.GetProperty("signer").GetString() ?? string.Empty;
        byte[] signature = Convert.FromBase64String(root.GetProperty("signature").GetString() ?? string.Empty);
        var declaredFiles = root.GetProperty("files").EnumerateArray().Select(file =>
            new PackageFileEntry(
                file.GetProperty("path").GetString() ?? string.Empty,
                file.GetProperty("length").GetInt64(),
                Sha256Digest.Parse(file.GetProperty("sha256").GetString() ?? string.Empty))).ToArray();
        var declaredManifest = new PackageFileManifest(declaredFiles);

        if (archive.Entries.Count == 0 || archive.Entries.Count > 4096 ||
            archive.Entries.GroupBy(entry => entry.FullName, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1) ||
            archive.Entries.Any(entry => !WindowsPackagePath.IsCanonical(entry.FullName) || string.IsNullOrEmpty(entry.Name) ||
                ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000))
        {
            throw new InvalidDataException("The Adapter package contains unsupported entries.");
        }

        var actualFiles = new List<PackageFileEntry>(archive.Entries.Count);
        long totalBytes = 0;
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (entry.FullName == EmbeddedSignaturePath)
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Length > MaximumUncompressedBytes - totalBytes)
            {
                throw new InvalidDataException("The Adapter package exceeds the uncompressed size limit.");
            }

            totalBytes += entry.Length;
            await using Stream stream = entry.Open();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[64 * 1024];
            long readBytes = 0;
            int count;
            while ((count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) != 0)
            {
                hash.AppendData(buffer, 0, count);
                readBytes += count;
            }

            if (readBytes != entry.Length)
            {
                throw new InvalidDataException("An Adapter package entry length is inconsistent.");
            }

            actualFiles.Add(new PackageFileEntry(entry.FullName, readBytes,
                new Sha256Digest(Convert.ToHexString(hash.GetHashAndReset()))));
        }

        var actualManifest = new PackageFileManifest(actualFiles);
        if (!PackageManifestHasher.Canonicalize(actualManifest).AsSpan()
            .SequenceEqual(PackageManifestHasher.Canonicalize(declaredManifest)))
        {
            throw new InvalidDataException("The Adapter package content does not match its signed inventory.");
        }

        var verifier = new RsaPackageSignatureVerifier(trustedKey, trustedSigner ?? signer);
        Result<PackageSignatureVerification> verification = await verifier.VerifyAsync(packageStream,
            declaredManifest, new AdapterPackageSignature(algorithm, signer, signature), cancellationToken)
            .ConfigureAwait(false);
        if (verification.IsFailure || !verification.Value.IsValid)
        {
            throw new CryptographicException("The Adapter package signature is invalid or untrusted.");
        }

        ZipArchiveEntry manifestEntry = archive.GetEntry("manifest.json")
            ?? throw new InvalidDataException("The Adapter manifest is missing.");
        if (manifestEntry.Length > 1024 * 1024) throw new InvalidDataException("The Adapter manifest is too large.");
        AdapterManifest manifest;
        await using (Stream manifestStream = manifestEntry.Open())
        {
            manifest = await AdapterPackageManifestReader.ReadSignedAsync(manifestStream, archive,
                actualFiles.Select(file => file.Path).ToArray(), cancellationToken).ConfigureAwait(false);
        }
        AdapterPackageCompatibility.Validate(manifest, runtimeIdentifier);
        string adapterId = manifest.AdapterId.ToString();
        string version = manifest.Version;
        if (expectedIdentity is not null && (adapterId != expectedIdentity.AdapterId || version != expectedIdentity.Version))
            throw new InvalidDataException("The signed package does not match the confirmed Adapter update.");
        string entrypoint = manifest.Entrypoints[runtimeIdentifier];
        if (!AdapterId.TryParse(adapterId, out _) ||
            !AdapterPackageVersion.TryParse(version, out _) ||
            !actualFiles.Any(file => string.Equals(file.Path, entrypoint, StringComparison.Ordinal)))
        {
            throw new InvalidDataException("The Adapter manifest identity or Worker entrypoint is invalid.");
        }

        // Bind the recorded package hash to the same open file used for trust and extraction.
        packageStream.Position = 0;
        byte[] packageHash = await SHA256.HashDataAsync(packageStream, cancellationToken).ConfigureAwait(false);
        var packageDigest = new Sha256Digest(Convert.ToHexString(packageHash));
        return new(manifest, signer, packageDigest, PackageManifestHasher.Compute(actualManifest));
    }

    internal static async Task<SignedProcessAdapterInstallation> PublishAsync(ZipArchive archive, VerifiedPackage verified,
        string installationRoot, string runtimeIdentifier, CancellationToken cancellationToken, Guid? publicationId = null)
    {
        AdapterManifest manifest = verified.Manifest;
        string entrypoint = manifest.Entrypoints[runtimeIdentifier];
        string rootDirectory = Path.GetFullPath(installationRoot);
        Directory.CreateDirectory(rootDirectory);
        string leaf = (publicationId ?? Guid.NewGuid()).ToString("N");
        string stagedDirectory = Path.Combine(rootDirectory, $".staging-{leaf}");
        string installedDirectory = Path.Combine(rootDirectory, leaf);
        if (Directory.Exists(stagedDirectory) || Directory.Exists(installedDirectory))
            throw new IOException("Adapter publication directory already exists.");
        try
        {
            Directory.CreateDirectory(stagedDirectory);
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                if (entry.FullName == EmbeddedSignaturePath)
                {
                    continue;
                }

                string target = Path.GetFullPath(Path.Combine(stagedDirectory,
                    entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
                if (!target.StartsWith(stagedDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("The Adapter package path escapes the installation directory.");
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await using Stream input = entry.Open();
                await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            }

            foreach (var payload in manifest.Entrypoints)
            {
                AdapterPackageCompatibility.ValidateExecutable(Path.Combine(stagedDirectory,
                    payload.Value.Replace('/', Path.DirectorySeparatorChar)), payload.Key);
            }
            Directory.Move(stagedDirectory, installedDirectory);
            return new SignedProcessAdapterInstallation(installedDirectory,
                Path.Combine(installedDirectory, entrypoint.Replace('/', Path.DirectorySeparatorChar)),
                manifest, verified.Digest)
            { SignedInventory = verified.Inventory };
        }
        finally
        {
            if (Directory.Exists(stagedDirectory))
            {
                Directory.Delete(stagedDirectory, recursive: true);
            }
        }
    }
}
