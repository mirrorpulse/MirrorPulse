using CfSharp;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp;

public sealed partial class MirrorPulseJournalUploadPump
{
    // A reviewed ordinary file that never entered the namespace has no
    // remote deletion to request. Missing registered files still require review.
    private async ValueTask<bool> TrySettleLooseFileAsync(MirrorPulseWorkerChangeCommand command, string path, CancellationToken token)
    {
        if (_fileSystem is null || _review is null || command.ItemId is not null || command.IsDirectory ||
            command.PreviousRelativePath is not null || command.Kind != MirrorPulseWorkerChangeKind.Delete ||
            await _catalog.ReadMutationAsync(command.OperationId, token).ConfigureAwait(false) is not null)
            return false;
        var route = _router.ResolvePath(path);
        var root = _router.GetRegistration(command.InstanceId, command.RootKey);
        if (route.InstanceId != command.InstanceId || route.RootKey != command.RootKey ||
            path != root.DirectoryName + "/" + command.RelativePath.Replace('\\', '/')) return false;
        var anchor = await _fileSystem.Root.InspectAsync(token).ConfigureAwait(false);
        if (anchor.LocalBinding is not { } binding) return false;
        var parent = await _catalog.ReadNamespaceMemberByBindingAsync(
            new(binding.VolumeSerialNumber, binding.SyncRootFileId, binding.LocalFileId), token).ConfigureAwait(false);
        if (parent is not { ParentMemberId: null, IsDirectory: true }) return false;
        string[] parts = path.Split('/');
        foreach (string name in parts[..^1])
        {
            parent = await _catalog.ReadNamespaceMemberChildAsync(parent.MemberId, name, token).ConfigureAwait(false);
            if (parent is not { IsDirectory: true } || parent.RootId != root.RootId) return false;
        }
        if (await _catalog.ReadNamespaceMemberChildAsync(parent.MemberId, parts[^1], token).ConfigureAwait(false) is not null ||
            (await _fileSystem.GetFile(path).InspectAsync(token).ConfigureAwait(false)).Exists) return false;

        await using (var tx = await _state.OpenStore.BeginTransactionAsync(token).ConfigureAwait(false))
        {
            var row = await tx.Operations.GetAsync(command.OperationId, token).ConfigureAwait(false);
            if (row is not { Kind: CloudStateOperationKind.Delete, ItemId: null } || row.Sequence != command.Sequence ||
                await tx.Items.GetByRelativePathAsync(path, token).ConfigureAwait(false) is not null ||
                await tx.Items.GetByRelativePathAsync(path.Replace('/', '\\'), token).ConfigureAwait(false) is not null)
                return false;
            await tx.RollbackAsync(token).ConfigureAwait(false);
        }
        var review = MirrorPulseFullRescanPolicy.CreateBlock(route, path, MirrorPulseLocalOperationBlockReason.NamespaceIdentityReviewRequired);
        if (!await _catalog.RecordLooseFileRemovalAsync(review, command.OperationId, command.RelativePath, command.ObservedAt, token)
            .ConfigureAwait(false)) return false;
        await _feed.AcknowledgeAsync([new CloudLocalChangeAcknowledgement(command.OperationId, null)], token).ConfigureAwait(false);
        return true;
    }
}
