using System.Security.Cryptography;
using System.Text.Json;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Security;

namespace MirrorPulse.Core.State;

internal sealed class AdapterPublisherTrust(string dataRoot, string edition)
{
    internal sealed record Grant(AdapterPublisher Identity, string PublicKey);
    private sealed record Policy(int Version, string Edition, Grant[] Grants);
    private static readonly JsonSerializerOptions PolicyJson = new() { AllowDuplicateProperties = false };
    private readonly string _path = Path.Combine(dataRoot, "state", "adapter-publishers.json");
    private readonly object _sync = new();

    internal static string Fingerprint(RSA key) => Sha256Digest.Compute(key.ExportSubjectPublicKeyInfo()).Hexadecimal;

    internal static RSA Import(string pem)
    {
        ReadOnlySpan<char> text = pem.AsSpan().Trim();
        if (text.Length > 16384 || !PemEncoding.TryFind(text, out var fields) ||
            text[fields.Location].Length != text.Length || !text[fields.Label].SequenceEqual("PUBLIC KEY"))
            throw new InvalidDataException("Select one public SubjectPublicKeyInfo PEM key.");
        var key = RSA.Create();
        try
        {
            key.ImportFromPem(text);
            if (key.KeySize is < 2048 or > 8192)
                throw new InvalidDataException("Unsupported Adapter publisher key size.");
            return key;
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    internal static void ValidateScope(AdapterPublisher identity)
    {
        if (!AdapterId.TryParse(identity.AdapterId, out var id) || id.Value != identity.AdapterId ||
            id.Value.StartsWith("com.mirrorpulse.", StringComparison.OrdinalIgnoreCase) ||
            !Sha256Digest.TryParse(identity.KeySha256, out var digest) || digest.Hexadecimal != identity.KeySha256)
            throw new InvalidDataException("Invalid or reserved Adapter identity.");
        foreach (string name in new[] { identity.Publisher, identity.Signer })
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 128 || name.Trim() != name ||
                name.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format) ||
                name.Equals(MirrorPulseOfficialAdapterTrust.Signer, StringComparison.OrdinalIgnoreCase) ||
                name.Equals("MirrorPulse", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid or reserved Adapter publisher.");
        }
        using RSA official = MirrorPulseOfficialAdapterTrust.CreatePublicKey();
        if (identity.KeySha256 == Fingerprint(official))
            throw new InvalidDataException("The official key cannot be imported as a third-party key.");
    }

    private Grant[] Read()
    {
        FileStream input;
        try { input = File.OpenRead(_path); }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
        using (input)
        {
            if (input.Length > 4 * 1024 * 1024) throw new InvalidDataException("Oversized publisher policy.");
            Policy? policy = JsonSerializer.Deserialize<Policy>(input, PolicyJson);
            if (policy is not { Version: 1, Grants.Length: <= 256 } || policy.Edition != edition ||
                policy.Grants.Any(grant => grant?.Identity is null || string.IsNullOrEmpty(grant.PublicKey)) ||
                policy.Grants.DistinctBy(grant => grant.Identity.AdapterId).Count() != policy.Grants.Length)
                throw new InvalidDataException("Invalid publisher policy for this edition.");
            return policy.Grants;
        }
    }

    internal AdapterPublisher[] List()
    {
        lock (_sync) return Read().Select(grant => grant.Identity).ToArray();
    }

    internal Grant? Find(string adapterId)
    {
        lock (_sync) return Read().SingleOrDefault(grant => grant.Identity.AdapterId == adapterId);
    }

    internal void Replace(string adapterId, string? expectedKey, Grant? replacement)
    {
        if (replacement is not null)
        {
            ValidateScope(replacement.Identity);
            using var key = Import(replacement.PublicKey);
            if (adapterId != replacement.Identity.AdapterId || Fingerprint(key) != replacement.Identity.KeySha256)
                throw new InvalidDataException("The public key does not match the reviewed identity.");
        }
        lock (_sync)
        {
            var grants = Read().ToList();
            Grant? existing = grants.SingleOrDefault(item => item.Identity.AdapterId == adapterId);
            if (existing?.Identity.KeySha256 != expectedKey || (existing is null && replacement is null))
                throw new InvalidOperationException("The publisher has changed. Review the package again.");
            if (existing is not null) grants.Remove(existing);
            if (replacement is not null) grants.Add(replacement);
            if (grants.Count > 256) throw new InvalidOperationException("The publisher list is full.");
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            string temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, new Policy(1, edition, grants.ToArray()));
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temporary, _path, overwrite: true);
            }
            finally { File.Delete(temporary); }
        }
    }

    internal T WhileTrusted<T>(InstalledAdapter installation, Func<T> start)
    {
        if (installation.PublisherKeySha256 is null) return start();
        lock (_sync)
        {
            var grant = Find(installation.AdapterId.Value);
            if (grant is null || grant.Identity.KeySha256 != installation.PublisherKeySha256 ||
                grant.Identity.Publisher != installation.Publisher || grant.Identity.Signer != installation.PublisherSigner)
                throw new UnauthorizedAccessException("The Adapter publisher is no longer trusted.");
            ValidateScope(grant.Identity);
            using var key = Import(grant.PublicKey);
            if (Fingerprint(key) != installation.PublisherKeySha256)
                throw new UnauthorizedAccessException("The Adapter public key has changed.");
            return start();
        }
    }
}
