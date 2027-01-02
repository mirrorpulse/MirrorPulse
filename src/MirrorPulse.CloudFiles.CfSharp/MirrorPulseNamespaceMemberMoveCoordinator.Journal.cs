using System.Security.Cryptography;
using CfSharp;
using MirrorPulse.Core.State;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.CloudFiles.CfSharp;

public sealed partial class MirrorPulseNamespaceMemberMoveCoordinator
{
    internal async ValueTask<bool> TryObserveDirectoryAsync(MirrorPulseWorkerChangeCommand command,
        MirrorPulseNamespaceMemberRegistration member, string source, string target, CancellationToken token)
    {
        if (command is not { Kind: MirrorPulseWorkerChangeKind.Move, IsDirectory: true, ItemId: { } itemId } ||
            member.RootId is null || !member.IsDirectory || member.ParentMemberId is null ||
            source.LastIndexOf('/') <= 0 || target.LastIndexOf('/') <= 0 ||
            target.StartsWith(source + "/", StringComparison.OrdinalIgnoreCase)) return false;
        var root = _router.GetRegistration(command.InstanceId, command.RootKey);
        if (root.RootId != member.RootId || command.PreviousRelativePath is null ||
            (command.PreviousRootKey ?? command.RootKey) != command.RootKey ||
            (command.PreviousInstanceId ?? command.InstanceId) != command.InstanceId ||
            source != root.DirectoryName + "/" + command.PreviousRelativePath.Replace('\\', '/') ||
            target != root.DirectoryName + "/" + command.RelativePath.Replace('\\', '/')) return false;
        return await _actor.RunAsync(async stop =>
        {
            var current = await _catalog.ReadNamespaceMemberLocationAsync(member.MemberId, stop).ConfigureAwait(false);
            var identity = await _catalog.ReadNamespaceMemberIdentityAsync(member.MemberId, stop).ConfigureAwait(false);
            if (current.RelativePath != source || identity.ItemId != itemId ||
                (await _fileSystem.GetDirectory(source).InspectAsync(stop).ConfigureAwait(false)).Exists) return false;
            var parent = _fileSystem.GetDirectory(target).Parent;
            if (parent is null || (await parent.InspectAsync(stop).ConfigureAwait(false)).LocalBinding is not { } binding) return false;
            var destination = await _catalog.ReadNamespaceMemberByBindingAsync(
                new(binding.VolumeSerialNumber, binding.SyncRootFileId, binding.LocalFileId), stop).ConfigureAwait(false);
            if (destination is not { IsDirectory: true } || destination.RootId != root.RootId ||
                (await _catalog.ReadNamespaceMemberLocationAsync(destination.MemberId, stop).ConfigureAwait(false)).RelativePath != target[..target.LastIndexOf('/')])
                return false;
            MirrorPulseObservedDirectoryMove receipt;
            await using (var tx = await _state.OpenStore.BeginTransactionAsync(stop).ConfigureAwait(false))
            {
                var row = await tx.Operations.GetAsync(command.OperationId, stop).ConfigureAwait(false);
                if (row is not { Kind: CloudStateOperationKind.Move } || row.Sequence != command.Sequence || row.ItemId != itemId)
                    return false;
                receipt = new(command.OperationId, command.Sequence, Convert.ToHexString(SHA256.HashData(row.Payload.Span)));
                await tx.RollbackAsync(stop).ConfigureAwait(false);
            }
            var intent = await _catalog.ReadNamespaceMemberMoveAsync(receipt.PositionId, stop).ConfigureAwait(false);
            if (intent is null)
                intent = await PrepareDirectoryMoveAdmittedAsync(receipt.PositionId, member, destination.MemberId,
                    target[(target.LastIndexOf('/') + 1)..], null, stop, receipt).ConfigureAwait(false);
            if (intent.Source.RelativePath != source || intent.Target.RelativePath != target || intent.MemberId != member.MemberId ||
                intent.ItemId != itemId || MirrorPulseObservedDirectoryMove.Read(intent) != receipt) return false;
            await ExecuteAdmittedAsync(intent.OperationId, stop).ConfigureAwait(false);
            return true;
        }, token).ConfigureAwait(false);
    }

    private async Task RequireJournalTreeAsync(MirrorPulseNamespaceMemberMoveIntent intent,
        IReadOnlyList<MirrorPulseNamespaceDirectoryMoveEntry> entries, MirrorPulseObservedDirectoryMove receipt,
        CancellationToken token)
    {
        if ((await _fileSystem.GetDirectory(intent.Source.RelativePath).InspectAsync(token).ConfigureAwait(false)).Exists)
            throw new InvalidDataException("The observed directory source was reused.");
        await using var tx = await _state.OpenStore.BeginTransactionAsync(token).ConfigureAwait(false);
        var original = await tx.Operations.GetAsync(receipt.OperationId, token).ConfigureAwait(false);
        if (original is not { Kind: CloudStateOperationKind.Move } || original.ItemId != intent.ItemId ||
            original.Sequence != receipt.Sequence || Convert.ToHexString(SHA256.HashData(original.Payload.Span)) != receipt.PayloadSha256)
            throw new InvalidDataException("The directory journal observation changed before settlement.");
        foreach (var entry in entries)
        {
            var row = await tx.Items.GetByItemIdAsync(entry.Identity.ItemId!.Value, token).ConfigureAwait(false);
            if (row is null || row.IsTombstone || string.IsNullOrEmpty(row.RemoteRevision) ||
                row.Kind != (entry.IsDirectory ? CloudItemKind.Directory : CloudItemKind.File) ||
                row.RemoteId != entry.Identity.RemoteId ||
                row.RelativePath.Replace('\\', '/') != DirectoryMoveMemberPath(entry, intent, atTarget: true))
                throw new InvalidDataException("The observed subtree lacks a matching accepted official projection.");
        }
        await tx.RollbackAsync(token).ConfigureAwait(false);
    }
}
