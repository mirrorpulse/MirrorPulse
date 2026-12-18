using CfSharp;
using MirrorPulse.Core.State;

namespace MirrorPulse.CloudFiles.CfSharp;

/// <summary>Read-only local observations. These counts never authorize removal or prove remote availability.</summary>
public sealed record MirrorPulseRemovalInventory(long Resident = 0, long OnlineOnly = 0, long Partial = 0,
    long Unknown = 0, long Unsynced = 0, long HydrationUpperBoundBytes = 0)
{
    internal MirrorPulseRemovalInventory AddFile(CloudContentAvailability availability, long? length, bool dirty)
    {
        checked
        {
            var next = dirty ? this with { Unsynced = Unsynced + 1 } : this;
            if (length is not long size || size < 0) return next with { Unknown = Unknown + 1 };
            return availability switch
            {
                CloudContentAvailability.FullyAvailable => next with { Resident = Resident + 1 },
                CloudContentAvailability.OnlineOnly => next with
                {
                    OnlineOnly = OnlineOnly + 1,
                    HydrationUpperBoundBytes = HydrationUpperBoundBytes + size
                },
                CloudContentAvailability.PartiallyAvailable => next with
                {
                    Partial = Partial + 1,
                    HydrationUpperBoundBytes = HydrationUpperBoundBytes + size
                },
                _ => next with { Unknown = Unknown + 1 },
            };
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.26100")]
    internal static async ValueTask<MirrorPulseRemovalInventory> ReadAsync(CloudFileSystem fileSystem,
        MirrorPulseNamespaceMemberInspector inspector, MirrorPulseProductCatalog catalog, CancellationToken token)
    {
        var inventory = new MirrorPulseRemovalInventory();
        var pending = new Queue<CloudDirectory>();
        pending.Enqueue(fileSystem.Root);
        while (pending.TryDequeue(out var directory))
        {
            await foreach (var child in directory.EnumerateLocalChildrenAsync(cancellationToken: token).ConfigureAwait(false))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var snapshot = await child.InspectAsync(token).ConfigureAwait(false);
                    bool folder = child.Kind == CloudItemKind.Directory;
                    if (!snapshot.Exists || snapshot.IsTombstone || snapshot.Kind != child.Kind ||
                        snapshot.Attributes is not { } attributes ||
                        !snapshot.IsPlaceholder && attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        inventory = inventory with { Unknown = checked(inventory.Unknown + 1) };
                        continue;
                    }
                    // Do not traverse unregistered directories, junctions or aliases.
                    var observed = await inspector.InspectAsync(child.RelativePath, folder, token).ConfigureAwait(false);
                    var location = await catalog.ReadNamespaceMemberLocationAsync(observed.MemberId, token).ConfigureAwait(false);
                    if (observed.RelativePath != location.RelativePath || observed.ActualParentMemberId != location.ParentMemberId)
                    {
                        inventory = inventory with { Unknown = checked(inventory.Unknown + 1) };
                        continue;
                    }
                    if (folder) pending.Enqueue(fileSystem.GetDirectory(child.RelativePath));
                    else inventory = inventory.AddFile(snapshot.IsPlaceholder ? snapshot.ContentAvailability :
                        CloudContentAvailability.FullyAvailable, snapshot.Length,
                        !snapshot.IsPlaceholder || snapshot.SynchronizationState != CloudSynchronizationState.InSync);
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    inventory = inventory with { Unknown = checked(inventory.Unknown + 1) };
                }
            }
        }
        return inventory;
    }
}
