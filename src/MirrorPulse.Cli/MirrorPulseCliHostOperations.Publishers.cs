using MirrorPulse.Control.Client;
using MirrorPulse.Core.Localization;

namespace MirrorPulse.Cli;

public sealed partial class MirrorPulseCliHostOperations
{
    private async Task<(object Result, string Human)> RunPublisherCommandAsync(MirrorPulseCliCommand command,
        ProductText text, CancellationToken token)
    {
        var args = command.Arguments;
        string Required(string name) => GetRequiredOption(args, name);
        string action = command.Path[1].ToLowerInvariant();
        if (action == "publishers")
        {
            var items = await _client.ListAdapterPublishersAsync(token).ConfigureAwait(false);
            return (items, items.Count == 0 ? text.Get("Install.None") :
                string.Join(Environment.NewLine, items.Select(item => AdapterReviewText.Describe(item, text))));
        }
        if (action != "review" && !HasFlag(args, "confirm"))
            throw new ArgumentException("Publisher changes require explicit confirmation.");
        if (action == "revoke")
        {
            var removed = await _client.RevokeAdapterPublisherAsync(new(Required("adapter-id"),
                Required("fingerprint").ToUpperInvariant()), token).ConfigureAwait(false);
            return (removed, text.LeftToRight(removed.AdapterId) + " · " + text.Get("Install.RevokeEffect"));
        }

        string path = Path.GetFullPath(Required("package"));
        string? pem;
        try
        {
            pem = GetOptionalOption(args, "public-key") is { } file
                ? await AdapterReviewText.ReadPublicKeyAsync(file, token).ConfigureAwait(false) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new ArgumentException("Select a public key file.");
        }
        var review = await _client.ReviewAdapterAsync(new(path, pem), token).ConfigureAwait(false);
        if (action == "review")
            return (review, AdapterReviewText.Describe(review, text) + Environment.NewLine +
                text.Get(review.Trusted ? "Common.Install" : "Install.Pin"));

        if (pem is null || review.Identity.AdapterId != Required("adapter-id") ||
            review.Identity.Publisher != Required("publisher") || review.Identity.Signer != Required("signer") ||
            !string.Equals(review.PackageSha256, Required("package-sha256"), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(review.PreviousKeySha256, GetOptionalOption(args, "replace-key"), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The reviewed package or publisher has changed.");
        var saved = await _client.TrustAdapterPublisherAsync(new(path, pem, review, Required("fingerprint")), token)
            .ConfigureAwait(false);
        return (saved, text.Get("Install.Publishers") + Environment.NewLine + AdapterReviewText.Describe(saved, text));
    }
}
