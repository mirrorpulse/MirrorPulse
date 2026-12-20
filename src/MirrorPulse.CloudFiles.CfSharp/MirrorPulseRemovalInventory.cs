using System.Security.Cryptography;
using System.Text.Json;
using CfSharp;
using MirrorPulse.Core.State;

namespace MirrorPulse.CloudFiles.CfSharp;

/// <summary>Read-only local observations. These counts never authorize removal or prove remote availability.</summary>
public sealed record MirrorPulseRemovalInventory(long Resident = 0, long OnlineOnly = 0, long Partial = 0,
    long Unknown = 0, long Unsynced = 0, long HydrationUpperBoundBytes = 0)
{
    // Opaque local preview witness only. A fresh remote check and native handle
    // verification are still required before any effect.
    public string? InventorySha256 { get; init; }
    public long ReleaseHydrationUpperBoundBytes { get; init; }

    internal sealed record Entry(string Path, Guid MemberId, Guid? ParentId, MirrorPulseLocalFileBinding Binding,
        bool Directory, long? Length, DateTimeOffset? LastWriteTime, string Availability, string SyncState,
        string? Revision, string IdentitySha256, long? ModifiedBytes);

    internal void RequireConfirmed(string digest)
    {
        if (Unknown != 0 || Unsynced != 0 || InventorySha256 is not { Length: 64 } || InventorySha256 != digest)
            throw new InvalidOperationException("Resolve local changes and confirm a current removal preview.");
    }

    internal static long RequiredHydrationBytes(IEnumerable<Entry> entries, bool releaseOnline) =>
        entries.Where(entry => !entry.Directory && (entry.Availability == nameof(CloudContentAvailability.PartiallyAvailable) ||
            !releaseOnline && entry.Availability == nameof(CloudContentAvailability.OnlineOnly)))
            .Sum(entry => entry.Length is >= 0 ? entry.Length.Value : throw new InvalidDataException("Missing hydration length."));

    internal void RequireMaterialized(IReadOnlyList<Entry> original, IReadOnlyList<Entry> current, bool releaseOnline)
    {
        var expected = original.Select(entry => entry.Directory ||
            releaseOnline && entry.Availability == nameof(CloudContentAvailability.OnlineOnly) ? entry :
            entry with { Availability = nameof(CloudContentAvailability.FullyAvailable) });
        RequireConfirmed(Fingerprint(expected));
        if (Fingerprint(current) != InventorySha256)
            throw new InvalidDataException("Removal inventory and materialized paths disagree.");
    }

    internal static string Fingerprint(IEnumerable<Entry> entries)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("MirrorPulse removal preview v1"u8);
        foreach (var entry in entries.OrderBy(value => value.Path, StringComparer.Ordinal))
            hash.AppendData(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(entry)));
        return Convert.ToHexString(hash.GetHashAndReset());
    }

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
                    HydrationUpperBoundBytes = HydrationUpperBoundBytes + size,
                    ReleaseHydrationUpperBoundBytes = ReleaseHydrationUpperBoundBytes + size
                },
                _ => next with { Unknown = Unknown + 1 },
            };
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows10.0.26100")]
    internal static async ValueTask<MirrorPulseRemovalInventory> ReadAsync(CloudFileSystem fileSystem,
        MirrorPulseNamespaceMemberInspector inspector, MirrorPulseProductCatalog catalog, CancellationToken token, List<Entry>? verifiedEntries = null)
    {
        var inventory = new MirrorPulseRemovalInventory();
        var entries = new List<Entry>();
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
                    var member = await catalog.ReadNamespaceMemberAsync(observed.MemberId, token).ConfigureAwait(false);
                    if (observed.RelativePath != location.RelativePath || observed.ActualParentMemberId != location.ParentMemberId ||
                        member is null || snapshot.LocalBinding is not { } binding || member.LocalObject !=
                        new MirrorPulseLocalFileBinding(binding.VolumeSerialNumber, binding.SyncRootFileId, binding.LocalFileId))
                    {
                        inventory = inventory with { Unknown = checked(inventory.Unknown + 1) };
                        continue;
                    }
                    entries.Add(new(observed.RelativePath, observed.MemberId, observed.ActualParentMemberId, member.LocalObject,
                        folder, snapshot.Length, snapshot.LastWriteTime, snapshot.ContentAvailability.ToString(),
                        snapshot.SynchronizationState.ToString(), snapshot.RemoteRevision,
                        Convert.ToHexString(SHA256.HashData(snapshot.PlaceholderIdentity.Span)), snapshot.ModifiedDataSize));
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
        token.ThrowIfCancellationRequested();
        if (inventory.Unknown == 0) verifiedEntries?.AddRange(entries);
        return inventory.Unknown == 0 ? inventory with { InventorySha256 = Fingerprint(entries) } : inventory;
    }
}
