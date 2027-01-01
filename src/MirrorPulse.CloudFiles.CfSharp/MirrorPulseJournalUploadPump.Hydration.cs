using CfSharp;
using MirrorPulse.Core.Contracts;

namespace MirrorPulse.CloudFiles.CfSharp;

public sealed partial class MirrorPulseJournalUploadPump
{
    internal MirrorPulseDemandProvider? HydrationSource { get; init; }

    internal Func<string, bool, CancellationToken, ValueTask>? ShellAvailability { get; init; }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _availabilityChecks =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Concurrent.ConcurrentQueue<(string Path, int Attempt)> _availabilityOrder = new();
    private Task? _availabilityWork;

    private void QueueAvailabilityCheck(string path) => QueueAvailabilityCheck(path, 0);

    private void QueueAvailabilityCheck(string path, int attempt)
    {
        if (ShellAvailability is not null && _availabilityChecks.TryAdd(path, 0))
            _availabilityOrder.Enqueue((path, attempt));
    }

    // Metadata is a hint only. Do not hold an upload scheduler reservation
    // during a recall, which will call back into the same Worker.
    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.26100")]
    private async ValueTask RefreshShellAvailabilityAsync(CancellationToken token)
    {
        if (_availabilityWork is { IsCompleted: false }) return;
        if (_availabilityWork is { } completed)
        {
            _availabilityWork = null;
            await completed.ConfigureAwait(false);
        }
        if (!_availabilityOrder.IsEmpty)
            _availabilityWork = Task.Run(() => ApplyShellRequestsAsync(token), token);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.26100")]
    private async Task ApplyShellRequestsAsync(CancellationToken token)
    {
        if (_fileSystem is null || ShellAvailability is null) return;
        // A metadata callback can precede journal acknowledgement or oplock release.
        // Process each hint at most once per pass and put retries behind newer work.
        int budget = Math.Min(8, _availabilityOrder.Count);
        for (int i = 0; i < budget && _availabilityOrder.TryDequeue(out var request); i++)
        {
            token.ThrowIfCancellationRequested();
            var (path, attempt) = request;
            _availabilityChecks.TryRemove(path, out _);
            try
            {
                var file = _fileSystem.GetFile(path);
                if (Directory.Exists(file.FullPath)) continue;
                var snapshot = await file.InspectAsync(token).ConfigureAwait(false);
                if (snapshot.Exists && snapshot.IsPlaceholder && !snapshot.IsTombstone &&
                    MirrorPulseFileAvailability.ShellRequest(snapshot.PinState, snapshot.ContentAvailability,
                        snapshot.SynchronizationState, snapshot.ModifiedDataSize) is { } pin)
                    await ShellAvailability(path, pin, token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
                InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
            {
                // Re-read the current intent on every retry. Never repeat the old pin
                // command or relax release checks, even when a retry was interrupted.
                if (attempt < 5 && !token.IsCancellationRequested)
                    QueueAvailabilityCheck(path, attempt + 1);
            }
        }
    }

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
