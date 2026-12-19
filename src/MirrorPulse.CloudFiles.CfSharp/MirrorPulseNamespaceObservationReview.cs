using System.Buffers.Binary;
using CfSharp;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp;

internal enum NamespaceReviewResult
{
    MemberUnavailable,
    MemberBindingMismatch,
    MemberParentMismatch,
    MemberLocationMismatch,
    MemberItemMismatch,
    MemberNativeAbsent,
    MemberJournalMismatch,
    MemberFileIndexMismatch,
    MemberOrdinaryUnverified,
    MemberRemoteMismatch,
    MemberMoveUnverified,
    MemberVerified,
}

/// <summary>Rejects unregistered objects and uncommitted path changes before any Worker effect.</summary>
/// <remarks>Does not replace the upload handle, revision preconditions or effect-specific recovery.</remarks>
internal sealed class MirrorPulseNamespaceObservationReview(CloudFileSystem fileSystem, MirrorPulseProductCatalog catalog,
    MirrorPulseRootRouter router, MirrorPulseNamespaceExecutionSession execution, MirrorPulseNamespaceActor actor)
{
    // This key fences a name only. It never supplies object identity or authorizes adoption.
    internal static Guid UnassignedNameId(string name)
    {
        if (string.IsNullOrEmpty(name) || name is "." or ".." || name.IndexOfAny(['/', '\\']) >= 0)
            throw new InvalidDataException("Expected an immediate child of the sync root.");
        return new Guid(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes("unassigned-root/" + name.ToUpperInvariant())).AsSpan(0, 16));
    }

    internal static bool Matches(MirrorPulseNamespaceMemberInspection observed, RootId root, string path, bool directory,
        MirrorPulseNamespaceMemberLocation location, MirrorPulseNamespaceMemberIdentity identity) =>
        Compare(observed, root, path, directory, location, identity) == NamespaceReviewResult.MemberVerified;

    private static NamespaceReviewResult Compare(MirrorPulseNamespaceMemberInspection observed, RootId root, string path,
        bool directory, MirrorPulseNamespaceMemberLocation location, MirrorPulseNamespaceMemberIdentity identity)
    {
        if (observed.MemberId == Guid.Empty || observed.MemberId != location.MemberId || observed.MemberId != identity.MemberId ||
            observed.RootId != root || observed.IsDirectory != directory) return NamespaceReviewResult.MemberBindingMismatch;
        if (observed.RelativePath != path || location.RelativePath != path) return NamespaceReviewResult.MemberLocationMismatch;
        if (observed.ActualParentMemberId is not { } parent || parent == Guid.Empty || location.ParentMemberId != parent)
            return NamespaceReviewResult.MemberParentMismatch;
        if (observed.NativeItemId is not { } item) return NamespaceReviewResult.MemberNativeAbsent;
        if (item == Guid.Empty || identity.ItemId != item)
            return NamespaceReviewResult.MemberItemMismatch;
        return string.IsNullOrWhiteSpace(identity.RemoteId) || identity.RemoteId != observed.NativeRemoteId
            ? NamespaceReviewResult.MemberRemoteMismatch : NamespaceReviewResult.MemberVerified;
    }

    internal async ValueTask<bool> IsRegisteredAsync(RootId root, string path, bool directory, string? previous, CancellationToken token) =>
        await ReviewAsync(root, path, directory, previous, token).ConfigureAwait(false) == NamespaceReviewResult.MemberVerified;

    // CfSharp creation and conversion rows may omit the scalar local index.
    // The inspector independently matched the complete registered volume/root/file
    // tuple against the retained handle. Only an exact NTFS reference fits here.
    private static bool MatchesRegisteredIndex(MirrorPulseLocalFileBinding? binding, long index)
    {
        if (binding is null || binding.SyncRootFileId == Guid.Empty || index == 0) return false;
        Span<byte> id = stackalloc byte[16];
        binding.LocalFileId.TryWriteBytes(id);
        return BinaryPrimitives.ReadInt64LittleEndian(id) == index && BinaryPrimitives.ReadInt64LittleEndian(id[8..]) == 0;
    }

    internal static bool MatchesOrdinaryUpdate(MirrorPulseNamespaceMemberInspection observed,
        MirrorPulseNamespaceMemberIdentity identity, CloudItemState? saved, Guid? originalItem)
    {
        return !observed.IsDirectory && observed.NativeItemId is null && observed.NativeRemoteId is null &&
            observed.OrdinaryFileId is long local && originalItem is Guid item && item != Guid.Empty &&
            identity.ItemId == item && !string.IsNullOrWhiteSpace(identity.RemoteId) &&
            saved is { IsTombstone: false, Kind: CloudItemKind.File } && saved.ItemId == item &&
            saved.RemoteId == identity.RemoteId && !string.IsNullOrWhiteSpace(saved.RemoteRevision) &&
            saved.RelativePath.Replace('\\', '/') == observed.RelativePath && (saved.LocalFileId is null || saved.LocalFileId == local) &&
            MatchesRegisteredIndex(observed.RegisteredBinding, local);
    }

    internal async ValueTask<NamespaceReviewResult> ReviewAsync(RootId root, string path, bool directory, string? previous,
        CancellationToken token, MirrorPulseWorkerChangeCommand? update = null, ICloudStateStore? store = null)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)) return NamespaceReviewResult.MemberUnavailable;
        try
        {
            var inspector = new MirrorPulseNamespaceMemberInspector(fileSystem, catalog, router, execution, actor);
            var observed = await inspector.InspectAsync(path, directory, token).ConfigureAwait(false);
            var location = await catalog.ReadNamespaceMemberLocationAsync(observed.MemberId, token).ConfigureAwait(false);
            var identity = await catalog.ReadNamespaceMemberIdentityAsync(observed.MemberId, token).ConfigureAwait(false);
            var result = Compare(observed, root, path, directory, location, identity);
            // An in-place save can turn a registered placeholder into an ordinary file.
            // Never infer this transition from a path, a fresh creation, or a missing journal item.
            if (result == NamespaceReviewResult.MemberNativeAbsent && observed.OrdinaryFileId is not null &&
                previous is null && store is not null &&
                update is { Kind: MirrorPulseWorkerChangeKind.ContentUpdate, IsDirectory: false, ItemId: Guid item })
            {
                await using var tx = await store.BeginTransactionAsync(token).ConfigureAwait(false);
                var entry = await tx.Operations.GetAsync(update.OperationId, token).ConfigureAwait(false);
                var saved = await tx.Items.GetByItemIdAsync(item, token).ConfigureAwait(false);
                bool original = entry is { Kind: CloudStateOperationKind.ContentUpdate } &&
                    entry.Sequence == update.Sequence && entry.ItemId == item;
                await tx.RollbackAsync(token).ConfigureAwait(false);
                if (!original) return NamespaceReviewResult.MemberJournalMismatch;
                if (saved?.LocalFileId is long index && index != observed.OrdinaryFileId) return NamespaceReviewResult.MemberFileIndexMismatch;
                return MatchesOrdinaryUpdate(observed, identity, saved, item) ? NamespaceReviewResult.MemberVerified : NamespaceReviewResult.MemberOrdinaryUnverified;
            }
            if (result != NamespaceReviewResult.MemberVerified || previous is null) return result;
            if (location.CurrentPositionOperationId is not { } position) return NamespaceReviewResult.MemberMoveUnverified;
            var move = await catalog.ReadNamespaceMemberMoveAsync(position, token).ConfigureAwait(false);
            return move is not null && move.MemberId == observed.MemberId && move.RootId == root &&
                move.Source.RelativePath == previous && move.Target.RelativePath == path &&
                move.ItemId == identity.ItemId && move.RemoteId == identity.RemoteId && move.RemoteEntry is null &&
                await catalog.ReadNamespaceMemberMoveCompletionAsync(position, token).ConfigureAwait(false) is not null
                ? NamespaceReviewResult.MemberVerified : NamespaceReviewResult.MemberMoveUnverified;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or
            InvalidDataException or UnauthorizedAccessException)
        {
            // No usable identity evidence. Leave the original in the feed and the file in place.
            return NamespaceReviewResult.MemberUnavailable;
        }
    }
}
