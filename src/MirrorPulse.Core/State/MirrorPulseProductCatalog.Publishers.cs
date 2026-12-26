using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using MirrorPulse.Adapter.Sdk;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Packaging;
using MirrorPulse.Core.Security;

namespace MirrorPulse.Core.State;

public sealed partial class MirrorPulseProductCatalog
{
    public IReadOnlyList<AdapterPublisher> ListAdapterPublishers() => PublisherTrust.List();

    public async Task RevokeAdapterPublisherAsync(string adapterId, string expectedKey, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedKey);
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            PublisherTrust.Replace(adapterId, expectedKey, null);
        }
        finally { _gate.Release(); }
    }

    public async Task<AdapterPackageReview> ReviewAdapterAsync(string path, string runtimeIdentifier,
        string? publicKeyPem, CancellationToken token)
    {
        await using var input = File.OpenRead(path);
        using var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        var result = await VerifyForEditionAsync(input, archive, path + ".signature.json", runtimeIdentifier,
            publicKeyPem, null, token).ConfigureAwait(false);
        foreach (var payload in result.Package.Manifest.Entrypoints)
        {
            var entry = archive.GetEntry(payload.Value) ?? throw new InvalidDataException("Missing Worker.");
            // Inspect PE headers without extracting executable code or allocating the entire image.
            byte[] header = new byte[Math.Min(entry.Length, 1024 * 1024)];
            await using var stream = entry.Open();
            await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
            using var image = new MemoryStream(header, writable: false);
            AdapterPackageCompatibility.ValidateExecutable(image, payload.Key);
        }
        return result.Review;
    }

    public async Task TrustAdapterPublisherAsync(string path, string runtimeIdentifier, string publicKeyPem,
        AdapterPackageReview confirmed, string independentKeySha256, CancellationToken token)
    {
        if (confirmed.Official || !Sha256Digest.TryParse(independentKeySha256, out var expected) ||
            expected.Hexadecimal != confirmed.Identity.KeySha256)
            throw new InvalidDataException("The independent publisher fingerprint does not match.");
        var actual = await ReviewAdapterAsync(path, runtimeIdentifier, publicKeyPem, token).ConfigureAwait(false);
        if (actual != confirmed)
            throw new InvalidDataException("The reviewed package or publisher has changed.");
        using RSA key = AdapterPublisherTrust.Import(publicKeyPem);
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            PublisherTrust.Replace(actual.Identity.AdapterId, actual.PreviousKeySha256,
                new(actual.Identity, key.ExportSubjectPublicKeyInfoPem()));
        }
        finally { _gate.Release(); }
    }

    private async Task<(SignedProcessAdapterInstaller.VerifiedPackage Package, AdapterPackageReview Review)>
        VerifyForEditionAsync(FileStream input, ZipArchive archive, string signaturePath, string runtime,
            string? candidate, AdapterPackageIdentity? update, CancellationToken token)
    {
        // The unsigned hint only selects a candidate key. Check the authenticated manifest below.
        var entry = archive.GetEntry("manifest.json") ?? throw new InvalidDataException("Missing Adapter manifest.");
        if (entry.Length > 1024 * 1024) throw new InvalidDataException("Oversized Adapter manifest.");
        string id;
        await using (var stream = entry.Open())
        {
            using var document = await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { AllowDuplicateProperties = false },
                token).ConfigureAwait(false);
            id = document.RootElement.GetProperty("adapterId").GetString() ?? string.Empty;
        }
        if (!AdapterId.TryParse(id, out var parsed) || parsed.Value != id ||
            (_edition.DirectAdapterId is { } direct && direct != parsed))
            throw new InvalidDataException("The Adapter ID is invalid for this edition.");

        var grant = id.StartsWith("com.mirrorpulse.", StringComparison.OrdinalIgnoreCase) ? null : PublisherTrust.Find(id);
        bool official = candidate is null && grant is null;
        using RSA key = official ? MirrorPulseOfficialAdapterTrust.CreatePublicKey()
            : AdapterPublisherTrust.Import(candidate ?? grant!.PublicKey);
        string fingerprint = AdapterPublisherTrust.Fingerprint(key);
        var package = await SignedProcessAdapterInstaller.VerifyAsync(input, archive, signaturePath, runtime, key,
            official ? MirrorPulseOfficialAdapterTrust.Signer : candidate is null ? grant!.Identity.Signer : null,
            update, token).ConfigureAwait(false);
        if (package.Manifest.AdapterId.Value != id)
            throw new InvalidDataException("The signed Adapter ID does not match the selected publisher.");
        var identity = new AdapterPublisher(id, package.Manifest.Publisher, package.Signer, fingerprint);
        if (!official)
        {
            AdapterPublisherTrust.ValidateScope(identity);
            if (package.Manifest.RootDefinitions.Count != 1)
                throw new InvalidDataException("A third-party Adapter must declare one root.");
        }
        bool trusted = official || grant?.Identity == identity;
        if (!trusted && candidate is null)
            throw new CryptographicException("The Adapter publisher does not match the authorized scope.");
        return (package, new(identity, package.Manifest.Version, package.Digest.Hexadecimal, official, trusted,
            grant?.Identity.KeySha256));
    }

    private async Task<InstalledAdapter> InstallForEditionAsync(string packagePath, string signaturePath,
        string installationRoot, string runtimeIdentifier, AdapterUpdateBinding? update, Guid? operationId,
        Action? beginCommit, string? expectedDigest, CancellationToken token)
    {
        await using var input = File.OpenRead(packagePath);
        using var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        var (verified, review) = await VerifyForEditionAsync(input, archive, signaturePath, runtimeIdentifier,
            null, update?.Identity, token).ConfigureAwait(false);
        if (update is not null && update.PublisherKey != (review.Official ? null : review.Identity.KeySha256))
            throw new CryptographicException("The update publisher has changed since discovery.");
        if (expectedDigest is not null && review.PackageSha256 != expectedDigest)
            throw new InvalidDataException("The Adapter package changed after review.");
        using var publication = new AdapterPublication(installationRoot);
        var installation = await SignedProcessAdapterInstaller.PublishAsync(archive, verified, installationRoot,
            runtimeIdentifier, token, publication.Begin()).ConfigureAwait(false);
        return await RecordInstallationAsync(installation, packagePath, update, operationId, beginCommit,
            review.Official ? null : review.Identity, token).ConfigureAwait(false);
    }
}
