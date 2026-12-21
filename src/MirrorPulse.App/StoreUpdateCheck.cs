using System.Runtime.InteropServices;
using Windows.ApplicationModel;
using Windows.Networking.Connectivity;
using Windows.Services.Store;
using Windows.System;

namespace MirrorPulse.App;

internal enum StoreUpdateState
{
    StoreUnavailable,
    NotListed,
    Offline,
    Failed,
    Current,
    Available,
}

internal sealed record StoreUpdateResult(StoreUpdateState State, Uri? Listing = null);
internal sealed record StoreProductLookup(string? ProductId, Exception? Error = null);

internal interface IStoreUpdateSource
{
    Task<bool> HasStoreAsync(CancellationToken token);
    string? StoreInstalledFamily();
    bool IsOffline();
    Task<StoreProductLookup> FindProductAsync(CancellationToken token);
    Task<IReadOnlyList<string>> ReadUpdateFamiliesAsync(CancellationToken token);
}

internal static class StoreUpdateCheck
{
    private static readonly Uri StoreHome = new("ms-windows-store://home");

    internal static Task<StoreUpdateResult> CheckAsync(CancellationToken token) =>
        CheckAsync(new WindowsStoreUpdateSource(), token);

    internal static async Task<StoreUpdateResult> CheckAsync(IStoreUpdateSource source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (!await source.HasStoreAsync(token).ConfigureAwait(false))
                return new(StoreUpdateState.StoreUnavailable);

            if (source.StoreInstalledFamily() is not { } family)
                return new(StoreUpdateState.NotListed);
            if (source.IsOffline()) return new(StoreUpdateState.Offline);

            var current = await source.FindProductAsync(token).ConfigureAwait(false);
            if (current.Error is { } error)
                return new(source.IsOffline() || IsOfflineError(error) ? StoreUpdateState.Offline : StoreUpdateState.Failed);
            if (current.ProductId is not { Length: 12 } productId || !productId.All(char.IsAsciiLetterOrDigit))
                return new(StoreUpdateState.NotListed);

            var updates = await source.ReadUpdateFamiliesAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            bool available = updates.Contains(family, StringComparer.Ordinal);
            return available ? new(StoreUpdateState.Available, new Uri($"ms-windows-store://pdp/?ProductId={productId}")) :
                new(StoreUpdateState.Current);
        }
        catch (COMException error) when (error.HResult == unchecked((int)0x80073D54))
        {
            return new(StoreUpdateState.NotListed);
        }
        catch (Exception error) when (error is COMException or InvalidOperationException)
        {
            return new(source.IsOffline() || IsOfflineError(error) ? StoreUpdateState.Offline : StoreUpdateState.Failed);
        }
    }

    private static bool IsOfflineError(Exception error) => error.HResult == unchecked((int)0x803F700C) ||
        error.HResult == unchecked((int)0x800704CF);

    private sealed class WindowsStoreUpdateSource : IStoreUpdateSource
    {
        private StoreContext? _store;
        private StoreContext Store => _store ??= StoreContext.GetDefault();

        public async Task<bool> HasStoreAsync(CancellationToken token) =>
            await Launcher.QueryUriSupportAsync(StoreHome, LaunchQuerySupportType.Uri).AsTask(token).ConfigureAwait(false) ==
            LaunchQuerySupportStatus.Available;

        public string? StoreInstalledFamily()
        {
            var package = Package.Current;
            return package.SignatureKind == PackageSignatureKind.Store && !package.IsDevelopmentMode ?
                package.Id.FamilyName : null;
        }

        public bool IsOffline() => NetworkInformation.GetInternetConnectionProfile()?.GetNetworkConnectivityLevel()
            is null or NetworkConnectivityLevel.None or NetworkConnectivityLevel.LocalAccess;

        public async Task<StoreProductLookup> FindProductAsync(CancellationToken token)
        {
            var result = await Store.GetStoreProductForCurrentAppAsync().AsTask(token).ConfigureAwait(false);
            return new(result.Product?.StoreId, result.ExtendedError);
        }

        public async Task<IReadOnlyList<string>> ReadUpdateFamiliesAsync(CancellationToken token)
        {
            var updates = await Store.GetAppAndOptionalStorePackageUpdatesAsync().AsTask(token).ConfigureAwait(false);
            return updates.Select(update => update.Package.Id.FamilyName).ToArray();
        }
    }
}
