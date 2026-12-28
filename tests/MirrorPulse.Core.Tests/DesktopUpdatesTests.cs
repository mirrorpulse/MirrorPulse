using System.Net;
using System.Text.Json;
using MirrorPulse.Core.Packaging;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class DesktopUpdatesTests
{
    private const string Official = "mirrorpulse/MirrorPulse";

    private static object Release(string version, string arch = "arm64", string repository = Official,
        string prefix = "MirrorPulse", bool draft = false, bool? preview = null, string? assetRepository = null)
    {
        var name = $"{prefix}-{version}-{arch}.msi";
        return new
        {
            draft,
            prerelease = preview ?? version.Contains('-', StringComparison.Ordinal),
            tag_name = "v" + version,
            html_url = $"https://github.com/{repository}/releases/tag/v{version}",
            assets = new[]
            {
                new
                {
                    name,
                    state = "uploaded",
                    size = 1234,
                    browser_download_url = $"https://github.com/{assetRepository ?? repository}/releases/download/v{version}/{name}"
                }
            }
        };
    }

    private static HttpResponseMessage Page(params object[] releases) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(releases))
    };

    [TestMethod]
    [DataRow("1.0.0-preview.2", "2.0.0-preview.10")]
    [DataRow("2.0.0-preview.9", "2.0.0-preview.10")]
    [DataRow("1.0.0", "1.1.0")]
    [DataRow("1.1.0-preview.2", "2.0.0-preview.10")]
    public async Task SelectsHighestEligibleNativeAssetAcrossPages(string installed, string expected)
    {
        int page = 0;
        using var client = new HttpClient(new Handler(uri =>
        {
            Assert.AreEqual($"https://api.github.com/repos/{Official}/releases?per_page=100&page={++page}", uri.AbsoluteUri);
            return page == 1 ? Page(Enumerable.Repeat(Release("1.0.0"), 100).ToArray()) :
                Page(Release("2.0.0-preview.10"), Release("2.0.0-preview.9"), Release("1.1.0"),
                    Release("3.0.0", "x64"), Release("4.0.0", draft: true), Release("5.0.0", repository: "other/repo"),
                    Release("6.0.0", assetRepository: "other/repo"), Release("7.0.0", preview: true), Release("99.0.0-beta.1"));
        }));
        var updates = new DesktopUpdates(client, ProductInfo.Edition, "other/repo", "arm64", installed);
        var result = await updates.CheckAsync();
        Assert.AreEqual(2, page);
        Assert.AreEqual(DesktopUpdateState.Available, result.State);
        Assert.AreEqual(expected, result.Version);
        Assert.AreEqual(new Uri($"https://github.com/{Official}/releases/tag/v{expected}"), result.ReleasePage);
    }

    [TestMethod]
    public async Task DistinguishesEmptyCurrentInvalidRateLimitedAndOffline()
    {
        var results = new Queue<Func<HttpResponseMessage>>(
        [
            () => Page(),
            () => Page(Release("1.0.0", "x64")),
            () => Page(Release("1.0.0-preview.255")),
            () => Page(Release("1.0.0")),
            () => Page(Release("01.0.0")),
            () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{") },
            () => new HttpResponseMessage(HttpStatusCode.TooManyRequests),
            () => new HttpResponseMessage(HttpStatusCode.NotFound),
            () => throw new HttpRequestException()
        ]);
        using var client = new HttpClient(new Handler(_ => results.Dequeue()()));
        var updates = new DesktopUpdates(client, ProductInfo.Edition, null, "arm64", "1.0.0");
        foreach (var expected in new[] { DesktopUpdateState.NoRelease, DesktopUpdateState.NoRelease, DesktopUpdateState.NoRelease,
            DesktopUpdateState.Current, DesktopUpdateState.InvalidResponse, DesktopUpdateState.InvalidResponse,
            DesktopUpdateState.RateLimited, DesktopUpdateState.Unavailable, DesktopUpdateState.Offline })
        {
            var result = await updates.CheckAsync();
            Assert.AreEqual(expected, result.State);
            Assert.IsNull(result.ReleasePage);
        }
    }

    [TestMethod]
    public async Task CustomRequiresIndependentSourceAndExactEditionAsset()
    {
        var custom = new MirrorPulseEdition("demo", "Demo", Guid.NewGuid());
        using var client = new HttpClient(new Handler(uri =>
        {
            Assert.AreEqual("/repos/team/demo/releases", uri.AbsolutePath);
            return Page(Release("1.0.0", "x64", "team/demo", "MirrorPulse.demo"), Release("2.0.0", "x64", "team/demo"));
        }));
        foreach (var invalid in new[] { null, "", "mirrorpulse/mirrorpulse", "team/..", "team/demo?q=1", "https://example.org" })
        {
            var disabled = new DesktopUpdates(client, custom, invalid, "x64", "1.0.0-preview.255");
            Assert.IsNull(disabled.Releases);
            Assert.AreEqual(DesktopUpdateState.Disabled, (await disabled.CheckAsync()).State);
        }
        var updates = new DesktopUpdates(client, custom, "team/demo", "x64", "1.0.0-preview.255");
        Assert.AreEqual("1.0.0", (await updates.CheckAsync()).Version);
    }

    [TestMethod]
    public void FailedChecksAlsoConsumeTheFullDailyWindow()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.IsTrue(DesktopUpdatePreferences.IsDue(now, null));
        Assert.IsFalse(DesktopUpdatePreferences.IsDue(now.AddSeconds(86399), now.ToUnixTimeSeconds()));
        Assert.IsTrue(DesktopUpdatePreferences.IsDue(now.AddDays(1), now.ToUnixTimeSeconds()));
        Assert.IsFalse(DesktopUpdatePreferences.IsDue(now.AddDays(-1), now.ToUnixTimeSeconds()));
    }

    [TestMethod]
    public async Task BackgroundPollPersistsAttemptsAndSuppressesRepeatedNotices()
    {
        var settings = new Dictionary<string, object>(StringComparer.Ordinal);
        var start = DateTimeOffset.UtcNow;
        int requests = 0;
        using var client = new HttpClient(new Handler(_ => ++requests switch
        {
            1 => throw new HttpRequestException(),
            2 or 3 => Page(Release("1.0.1")),
            _ => Page(Release("1.0.2"))
        }));
        var source = new DesktopUpdates(client, ProductInfo.Edition, null, "arm64", "1.0.0");
        Task<DesktopUpdateResult?> Poll(int hours) => DesktopUpdatePreferences.PollAsync(
            source, start.AddHours(hours), key => settings.GetValueOrDefault(key),
            (key, value) => settings[key] = value, CancellationToken.None);

        Assert.IsNull(await Poll(0));
        Assert.IsNull(await Poll(23));
        Assert.AreEqual(1, requests);
        Assert.AreEqual("1.0.1", (await Poll(24))?.Version);
        settings["LastReleaseNotice"] = "1.0.1";
        Assert.IsNull(await Poll(48));
        settings["AutomaticReleaseChecks"] = 0;
        Assert.IsNull(await Poll(72));
        Assert.AreEqual(3, requests);
        Assert.AreEqual("1.0.2", (await source.CheckAsync()).Version);
        settings["AutomaticReleaseChecks"] = 1;
        Assert.AreEqual("1.0.2", (await Poll(72))?.Version);
        Assert.AreEqual(5, requests);
    }

    private sealed class Handler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request.RequestUri!));
    }
}
