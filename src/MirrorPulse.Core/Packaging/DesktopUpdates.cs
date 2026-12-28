using System.Globalization;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MirrorPulse.Core.Packaging;

public enum DesktopUpdateState
{
    Disabled, Available, Current, NoRelease, Offline, RateLimited, InvalidResponse, Unavailable
}

public sealed record DesktopUpdateResult(DesktopUpdateState State, string? Version = null, Uri? ReleasePage = null);

/// <summary>Checks public release metadata only. The browser handles all downloads.</summary>
public sealed partial class DesktopUpdates
{
    private const string Official = "mirrorpulse/MirrorPulse";
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10)
    })
    {
        Timeout = TimeSpan.FromSeconds(12),
        MaxResponseContentBufferSize = 8 * 1024 * 1024
    };

    private readonly HttpClient _client;
    private readonly string? _repository;
    private readonly string _prefix;
    private readonly string _architecture;
    private readonly string _installed;

    public static DesktopUpdates Current { get; } = new(Client, ProductInfo.Edition,
        typeof(ProductInfo).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .SingleOrDefault(a => a.Key == "MirrorPulse.ReleaseRepository")?.Value,
        RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant(), ProductInfo.ReleaseVersion);

    internal DesktopUpdates(HttpClient client, MirrorPulseEdition edition, string? repository, string architecture, string installed)
    {
        _client = client;
        _prefix = edition.IdentityPrefix;
        _architecture = architecture;
        _installed = installed;
        if (edition.Id == "standard")
            _repository = Official;
        else if (repository is not null && RepositoryPattern().IsMatch(repository) &&
            !repository.Equals(Official, StringComparison.OrdinalIgnoreCase))
            _repository = repository;
    }

    public Uri? Releases => _repository is null ? null : new Uri($"https://github.com/{_repository}/releases");

    public async Task<DesktopUpdateResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        if (_repository is null)
            return new(DesktopUpdateState.Disabled);
        if (!TryVersion(_installed, out var current) || _architecture is not ("x64" or "arm64"))
            return new(DesktopUpdateState.InvalidResponse);

        Version? best = null;
        string? latest = null;
        bool malformed = false;
        try
        {
            // Never follow server-supplied links. An incomplete scan cannot prove "up to date".
            for (int page = 1; page <= 10; page++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get,
                    $"https://api.github.com/repos/{_repository}/releases?per_page=100&page={page}");
                request.Headers.UserAgent.ParseAdd("MirrorPulse/1.0");
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                using var response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.TooManyRequests ||
                    (response.StatusCode == HttpStatusCode.Forbidden && (response.Headers.RetryAfter is not null ||
                    (response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.Contains("0")))))
                    return new(DesktopUpdateState.RateLimited);
                if (!response.IsSuccessStatusCode)
                    return new(DesktopUpdateState.Unavailable);

                using var data = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
                var items = data.RootElement;
                if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() > 100)
                    return new(DesktopUpdateState.InvalidResponse);
                foreach (var item in items.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("draft", out var draft) ||
                        draft.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        malformed = true;
                        continue;
                    }
                    if (draft.GetBoolean())
                        continue;
                    var tag = Text(item, "tag_name");
                    if (tag is not ['v', ..] || !TryVersion(tag[1..], out var candidate) ||
                        !item.TryGetProperty("prerelease", out var preview) ||
                        preview.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                        preview.GetBoolean() != (candidate.Revision != 256) ||
                        !string.Equals(Text(item, "html_url"), $"{Releases}/tag/{tag}", StringComparison.OrdinalIgnoreCase) ||
                        !item.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                    {
                        malformed = true;
                        continue;
                    }
                    if ((current.Revision == 256 && preview.GetBoolean()) || candidate <= best)
                        continue;

                    string name = $"{_prefix}-{tag[1..]}-{_architecture}.msi";
                    if (!assets.EnumerateArray().Any(asset =>
                        asset.ValueKind == JsonValueKind.Object && Text(asset, "name") == name &&
                        Text(asset, "state") == "uploaded" && asset.TryGetProperty("size", out var size) &&
                        size.ValueKind == JsonValueKind.Number && size.TryGetInt64(out long bytes) && bytes > 0 &&
                        string.Equals(Text(asset, "browser_download_url"), $"{Releases}/download/{tag}/{name}", StringComparison.OrdinalIgnoreCase)))
                        continue;
                    best = candidate;
                    latest = tag[1..];
                }
                if (items.GetArrayLength() < 100)
                {
                    if (best > current)
                        return new(DesktopUpdateState.Available, latest, new Uri($"{Releases}/tag/v{latest}"));
                    if (malformed)
                        return new(DesktopUpdateState.InvalidResponse);
                    return new(best is null ? DesktopUpdateState.NoRelease : DesktopUpdateState.Current);
                }
            }
            return new(DesktopUpdateState.Unavailable);
        }
        catch (JsonException) { return new(DesktopUpdateState.InvalidResponse); }
        catch (HttpRequestException) { return new(DesktopUpdateState.Offline); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return new(DesktopUpdateState.Offline); }
    }

    private static string? Text(JsonElement item, string key) =>
        item.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    private static bool TryVersion(string value, out Version result)
    {
        result = new Version();
        var match = VersionPattern().Match(value);
        if (!match.Success)
            return false;
        int Number(int n) => int.Parse(match.Groups[n].Value, CultureInfo.InvariantCulture);
        if (Number(1) > 255 || Number(2) > 255 || Number(3) > 255 || (match.Groups[4].Success && Number(4) > 255))
            return false;
        result = new Version(Number(1), Number(2), Number(3), match.Groups[4].Success ? Number(4) : 256);
        return true;
    }

    [GeneratedRegex(@"\A(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,2})(?:-preview\.([1-9][0-9]{0,2}))?\z")]
    private static partial Regex VersionPattern();

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9_-][A-Za-z0-9._-]{0,99}\z")]
    private static partial Regex RepositoryPattern();
}
