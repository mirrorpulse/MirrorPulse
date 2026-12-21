using System.Runtime.InteropServices;
using MirrorPulse.App;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class StoreUpdateCheckTests
{
    [TestMethod]
    public async Task OnlyAConfirmedOnlineStoreListingCanClaimNoUpdate()
    {
        var store = new ControlledStore { HasStore = false };
        Assert.AreEqual(StoreUpdateState.StoreUnavailable, (await CheckAsync(store)).State);
        Assert.AreEqual(0, store.NetworkRequests);

        store = new() { Family = null };
        Assert.AreEqual(StoreUpdateState.NotListed, (await CheckAsync(store)).State);
        Assert.AreEqual(0, store.NetworkRequests);

        store = new() { Offline = true };
        Assert.AreEqual(StoreUpdateState.Offline, (await CheckAsync(store)).State);
        Assert.AreEqual(0, store.NetworkRequests);

        store = new() { Product = new(null) };
        Assert.AreEqual(StoreUpdateState.NotListed, (await CheckAsync(store)).State);
        Assert.AreEqual(1, store.NetworkRequests);

        store = new() { Product = new(null, Marshal.GetExceptionForHR(unchecked((int)0x803F700C))) };
        Assert.AreEqual(StoreUpdateState.Offline, (await CheckAsync(store)).State);
        Assert.AreEqual(1, store.NetworkRequests);

        store = new() { Product = new(null, new InvalidOperationException("Store query failed")) };
        Assert.AreEqual(StoreUpdateState.Failed, (await CheckAsync(store)).State);
        Assert.AreEqual(1, store.NetworkRequests);

        store = new();
        var result = await CheckAsync(store);
        Assert.AreEqual(StoreUpdateState.Current, result.State);
        Assert.IsNull(result.Listing);
        Assert.AreEqual(2, store.NetworkRequests);
    }

    [TestMethod]
    public async Task UpdatesAndListingLinksAreScopedToTheInstalledEdition()
    {
        var standard = new ControlledStore { Updates = ["custom_family"] };
        Assert.AreEqual(StoreUpdateState.Current, (await CheckAsync(standard)).State);

        var custom = new ControlledStore
        {
            Family = "custom_family",
            Product = new("9NZ100000002"),
            Updates = ["standard_family", "custom_family"],
        };
        var result = await CheckAsync(custom);
        Assert.AreEqual(StoreUpdateState.Available, result.State);
        Assert.AreEqual("ms-windows-store://pdp/?ProductId=9NZ100000002", result.Listing?.AbsoluteUri);
    }

    [TestMethod]
    public async Task CancelledStoreQueryCannotBeReportedAsCurrent()
    {
        using var cancel = new CancellationTokenSource();
        var store = new ControlledStore { CancelDuringUpdate = cancel.Cancel };
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => StoreUpdateCheck.CheckAsync(store, cancel.Token));
        Assert.AreEqual(2, store.NetworkRequests);
    }

    private static Task<StoreUpdateResult> CheckAsync(ControlledStore source) =>
        StoreUpdateCheck.CheckAsync(source, CancellationToken.None);

    private sealed class ControlledStore : IStoreUpdateSource
    {
        public bool HasStore { get; init; } = true;
        public string? Family { get; init; } = "standard_family";
        public bool Offline { get; init; }
        public StoreProductLookup Product { get; init; } = new("9NZ100000001");
        public IReadOnlyList<string> Updates { get; init; } = [];
        public Action? CancelDuringUpdate { get; init; }
        public int NetworkRequests { get; private set; }

        public Task<bool> HasStoreAsync(CancellationToken token) => Task.FromResult(HasStore);
        public string? StoreInstalledFamily() => Family;
        public bool IsOffline() => Offline;

        public Task<StoreProductLookup> FindProductAsync(CancellationToken token)
        {
            NetworkRequests++;
            return Task.FromResult(Product);
        }

        public Task<IReadOnlyList<string>> ReadUpdateFamiliesAsync(CancellationToken token)
        {
            NetworkRequests++;
            CancelDuringUpdate?.Invoke();
            return Task.FromResult(Updates);
        }
    }
}
