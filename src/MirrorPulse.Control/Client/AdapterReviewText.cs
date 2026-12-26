using System.Security.Cryptography;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.Localization;

namespace MirrorPulse.Control.Client;

public static class AdapterReviewText
{
    public static async Task<string> ReadPublicKeyAsync(string path, CancellationToken token = default)
    {
        await using var stream = File.OpenRead(path);
        if (stream.Length > 16384) throw new InvalidDataException("The public key file is too large.");
        using var reader = new StreamReader(stream);
        string pem = (await reader.ReadToEndAsync(token).ConfigureAwait(false)).Trim();
        if (!PemEncoding.TryFind(pem, out var fields) || pem[fields.Location] != pem || pem[fields.Label] != "PUBLIC KEY")
            throw new InvalidDataException("Only one public key may be submitted.");
        return pem;
    }

    public static string Describe(AdapterPublisher identity, ProductText text) =>
        text.Format("Install.Identity", text.LeftToRight(identity.AdapterId), text.LeftToRight(identity.Publisher),
            text.LeftToRight(identity.Signer), text.LeftToRight(identity.KeySha256));

    public static string DescribeUpdate(AdapterUpdateCheck check, ProductText text)
    {
        if (check.InstalledPublisher is null || check.DeploymentName is null) return string.Empty;
        return text.Format("Adapters.DeployedVersionLabel", text.LeftToRight(check.DeploymentName)) +
            " · " + text.LeftToRight(check.CurrentVersion) + Environment.NewLine +
            Describe(check.InstalledPublisher, text) + Environment.NewLine + Environment.NewLine;
    }

    public static string Describe(AdapterPackageReview review, ProductText text)
    {
        string details = Describe(review.Identity, text) + Environment.NewLine +
            text.Format("Install.Review", text.LeftToRight(review.Version), text.LeftToRight(review.PackageSha256));
        if (review.PreviousKeySha256 is { } previous && previous != review.Identity.KeySha256)
            details += Environment.NewLine + text.Format("Install.Replace", text.LeftToRight(previous)) +
                Environment.NewLine + text.Get("Install.RevokeEffect");
        return details + Environment.NewLine + Environment.NewLine + text.Get("Install.Risk");
    }
}
