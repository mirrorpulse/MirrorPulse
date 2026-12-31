using CfSharp;
using MirrorPulse.Core.Contracts;

namespace MirrorPulse.CloudFiles.CfSharp;

public sealed partial class MirrorPulseJournalUploadPump
{
    internal MirrorPulseDemandProvider? HydrationSource { get; init; }

    // Windows can report pending indefinitely after an evicted file is
    // downloaded again. A range read is only a hint, never proof of sync.
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.26100")]
    private async Task RefreshHydratedFilesAsync(CancellationToken token)
    {
        if (HydrationSource is null || _fileSystem is null || _review is null || _namespaceWork is null) return;
        for (int i = 0; i < 8 && HydrationSource.Hydrations.Reader.TryRead(out var hint); i++)
        {
            try
            {
                var route = _router.Resolve(hint.Path, hint.Identity);
                var root = _router.GetRegistration(route.InstanceId, route.RootKey);
                if (root.State != RootRegistrationState.Active || !_mayDispatch(route.InstanceId) ||
                    !_namespaceWork.TryEnter([root.RootId], out var admission)) continue;
                using (admission)
                    await _scheduler.RunAsync(route.InstanceId, async stop =>
                    {
                        string path = root.DirectoryName + "/" + route.RelativePath;
                        var file = _fileSystem.GetFile(path);
                        var snapshot = await file.InspectAsync(stop).ConfigureAwait(false);
                        if (!Eligible(snapshot) || await _review.ReviewAsync(root.RootId, path, false, null, stop).ConfigureAwait(false) != NamespaceReviewResult.MemberVerified)
                            return false;
                        await _router.RequireCurrentCallbackAsync(route, hint.Identity, stop).ConfigureAwait(false);
                        await using var lease = await MirrorPulseWindowsNamespacePermissionLease.OpenMetadataAsync(file, _router, stop).ConfigureAwait(false);
                        var current = await file.InspectAsync(stop).ConfigureAwait(false);
                        if (current.LocalBinding != snapshot.LocalBinding || !Eligible(current) ||
                            (await _catalog.ReadNamespaceDispatchFencedRootsAsync(stop).ConfigureAwait(false)).Contains(root.RootId))
                            return false;
                        await file.SetPinStateAsync(CloudPinTarget.Unspecified, stop).ConfigureAwait(false);
                        return true;

                        bool Eligible(CloudItemSnapshot value) => value.Exists && !value.IsTombstone && value.IsPlaceholder &&
                            value.LocalBinding is not null && value.PinState == CloudPinState.Unpinned &&
                            value.ContentAvailability == CloudContentAvailability.FullyAvailable &&
                            MirrorPulseFileAvailability.IsClean(value.SynchronizationState, value.ModifiedDataSize) &&
                            value.PlaceholderIdentity.Span.SequenceEqual(hint.Identity);
                    }, token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
                InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
            {
                // A stale hint must never fail an upload or change the journal.
            }
        }
    }
}
