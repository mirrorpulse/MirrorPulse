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

internal static class StoreUpdateCheck
{
    private static readonly Uri StoreHome = new("ms-windows-store://home");

    internal static async Task<StoreUpdateResult> CheckAsync(CancellationToken token)
    {
        try
        {
            if (await Launcher.QueryUriSupportAsync(StoreHome, LaunchQuerySupportType.Uri).AsTask(token) !=
                LaunchQuerySupportStatus.Available)
                return new(StoreUpdateState.StoreUnavailable);

            // A sideload with the Store's package family still must not report "up to date".
            var package = Package.Current;
            if (package.SignatureKind != PackageSignatureKind.Store || package.IsDevelopmentMode)
                return new(StoreUpdateState.NotListed);
            if (IsOffline()) return new(StoreUpdateState.Offline);

            var store = StoreContext.GetDefault();
            var current = await store.GetStoreProductForCurrentAppAsync().AsTask(token);
            if (current.ExtendedError is { } error)
                return new(IsOffline() || IsOfflineError(error) ? StoreUpdateState.Offline : StoreUpdateState.Failed);
            if (current.Product?.StoreId is not { Length: 12 } productId || !productId.All(char.IsAsciiLetterOrDigit))
                return new(StoreUpdateState.NotListed);

            var updates = await store.GetAppAndOptionalStorePackageUpdatesAsync().AsTask(token);
            bool available = updates.Any(update => update.Package.Id.FamilyName == package.Id.FamilyName);
            return available ? new(StoreUpdateState.Available, new Uri($"ms-windows-store://pdp/?ProductId={productId}")) :
                new(StoreUpdateState.Current);
        }
        catch (COMException error) when (error.HResult == unchecked((int)0x80073D54))
        {
            return new(StoreUpdateState.NotListed);
        }
        catch (Exception error) when (error is COMException or InvalidOperationException)
        {
            return new(IsOffline() || IsOfflineError(error) ? StoreUpdateState.Offline : StoreUpdateState.Failed);
        }
    }

    private static bool IsOffline() => NetworkInformation.GetInternetConnectionProfile()?.GetNetworkConnectivityLevel()
        is null or NetworkConnectivityLevel.None or NetworkConnectivityLevel.LocalAccess;

    private static bool IsOfflineError(Exception error) => error.HResult == unchecked((int)0x803F700C) ||
        error.HResult == unchecked((int)0x800704CF);
}
