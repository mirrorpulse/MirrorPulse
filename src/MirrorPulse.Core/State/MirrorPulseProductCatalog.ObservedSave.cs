using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MirrorPulse.Core.Contracts;

namespace MirrorPulse.Core.State;

// A local name was replaced outside the Host. This receipt only releases the
// old name for a new birth. It is never a request to delete a remote file.
internal sealed record MirrorPulseObservedSave(Guid AcceptanceId, Guid OriginalItemId, string Revision,
    MirrorPulseLocalFileBinding Replacement, Guid ReplacementItemId, Guid FirstMoveId);

public sealed partial class MirrorPulseProductCatalog
{
    private static void ValidateObservedSave(MirrorPulseNamespaceRetirement record, MirrorPulseObservedSave save)
    {
        var intent = record.Intent;
        ValidatePermissionBinding(save.Replacement);
        if (record.Phase != MirrorPulseNamespaceRetirementPhase.Completed || record.CompletedAt is null ||
            record.StartedAt is not null || record.NativeDeletedAt is not null || record.StartedItemId is not null ||
            record.CompletedAt != intent.PreparedAt || intent.Version != 1 || intent.IsDirectory ||
            intent.BatchOperationId is not null || intent.RemoteEntry is not null || intent.TransferEntry is not null ||
            intent.ReleasedPlaceholder is not null || record.RecoveryReason is not null ||
            save.AcceptanceId == Guid.Empty || save.FirstMoveId == Guid.Empty || save.OriginalItemId == Guid.Empty ||
            save.ReplacementItemId == Guid.Empty || save.OriginalItemId == save.ReplacementItemId ||
            string.IsNullOrWhiteSpace(save.Revision) || save.Revision.Length > 4096 ||
            save.Replacement.VolumeSerialNumber != intent.LocalObject.VolumeSerialNumber ||
            save.Replacement.SyncRootFileId != intent.LocalObject.SyncRootFileId || save.Replacement == intent.LocalObject)
            throw new InvalidDataException("The observed save does not identify a distinct successor.");
    }

    internal static Guid MissingReviewId(InstanceId instance, Guid item, string? revision) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"missing/{instance}/{item:D}/{revision}")).AsSpan(0, 16));

    // A later acceptance for the replacement proves the temporary backup
    // disappeared as part of a save. Only its exact missing-version review
    // can be closed here. Unrelated deletion decisions remain untouched.
    internal async Task CompleteObservedSaveReviewAsync(Guid operationId, Guid successorMemberId, InstanceId instance,
        Guid acceptanceId, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            using var tx = _connection.BeginTransaction();
            var record = await ReadNamespaceRetirementCoreAsync(operationId, tx, token).ConfigureAwait(false);
            var successor = await ReadNamespaceMemberCoreAsync(successorMemberId, tx, token).ConfigureAwait(false);
            if (record?.ObservedSave is not { } save || successor is null || successor.LocalObject != save.Replacement ||
                successor.RootId != record.Intent.RootId || successor.OwnerSid != record.Intent.OwnerSid ||
                (await ReadNamespaceMemberLocationCoreAsync(successor, tx, token).ConfigureAwait(false)).RelativePath != record.Intent.RelativePath)
                throw new InvalidDataException("The save successor changed before completion.");
            var identity = await ReadNamespaceMemberIdentityCoreAsync(successor, tx, token).ConfigureAwait(false);
            var proof = await ReadContentAcceptanceProofCoreAsync(acceptanceId, token, tx).ConfigureAwait(false);
            if (proof is null || proof.UploadBinding.LocalObject != save.Replacement || identity.AcceptanceOperationId != acceptanceId ||
                identity.OriginalItemId != save.ReplacementItemId || identity.ItemId != proof.AcceptedItemId ||
                identity.RemoteId != proof.RemoteId || string.IsNullOrEmpty(proof.AcceptedRevision))
                throw new InvalidDataException("The replacement has no confirmed upload.");
            await using var clear = _connection.CreateCommand();
            clear.Transaction = tx;
            var reviewId = MissingReviewId(instance, save.OriginalItemId, save.Revision);
            clear.CommandText = "DELETE FROM blocked_local_operations WHERE operation_id=$id AND reason=$reason AND instance_id=$instance;";
            clear.Parameters.AddWithValue("$instance", instance.ToString());
            clear.Parameters.AddWithValue("$id", reviewId.ToString("D"));
            clear.Parameters.AddWithValue("$reason", (int)MirrorPulseLocalOperationBlockReason.LocalDeletionReviewRequired);
            await clear.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            tx.Commit();
        }
        finally { _gate.Release(); }
    }

    internal async Task RecordObservedSaveAsync(MirrorPulseNamespaceRetirementIntent intent, MirrorPulseObservedSave save,
        CancellationToken token)
    {
        ValidateNamespaceRetirementIntent(intent);
        var record = new MirrorPulseNamespaceRetirement(intent.OperationId, intent, MirrorPulseNamespaceRetirementPhase.Completed,
            CompletedAt: intent.PreparedAt)
        { ObservedSave = save };
        ValidateObservedSave(record, save);
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            using var transaction = _connection.BeginTransaction();
            var member = await ReadNamespaceMemberCoreAsync(intent.MemberId, transaction, token).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Missing predecessor.");
            await RequireNamespaceRetirableMemberAsync(member, transaction, token).ConfigureAwait(false);
            await RequireNamespaceMemberNameAsync(member, transaction, token).ConfigureAwait(false);
            await RequireNamespaceMoveRootUnfencedAsync(intent.RootId, null, transaction, token).ConfigureAwait(false);
            await RequireNoRegisteredDescendantsAsync(intent.MemberId, transaction, token).ConfigureAwait(false);
            var location = await ReadNamespaceMemberLocationCoreAsync(member, transaction, token).ConfigureAwait(false);
            var identity = await ReadNamespaceMemberIdentityCoreAsync(member, transaction, token).ConfigureAwait(false);
            var acceptance = await ReadContentAcceptanceProofCoreAsync(save.AcceptanceId, token, transaction).ConfigureAwait(false);
            if (acceptance is null || acceptance.AcceptedRevision != save.Revision ||
                acceptance.AcceptedItemId != save.OriginalItemId || acceptance.RemoteId != identity.RemoteId ||
                acceptance.UploadBinding.LocalObject != member.LocalObject ||
                member.IsDirectory || member.RootId != intent.RootId || member.OwnerSid != intent.OwnerSid ||
                member.LocalObject != intent.LocalObject || location.RelativePath != intent.RelativePath ||
                identity.AcceptanceOperationId != save.AcceptanceId || identity.ItemId != save.OriginalItemId)
                throw new InvalidOperationException("The observed save predecessor changed.");
            await using var command = _connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM namespace_member_names WHERE member_id=$member;";
            command.Parameters.AddWithValue("$member", intent.MemberId.ToString("D"));
            if (await command.ExecuteNonQueryAsync(token).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("The predecessor no longer owns this name.");
            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(record, TopologyJsonOptions);
            command.CommandText = "INSERT INTO namespace_member_retirements(operation_id,member_id,payload,fingerprint,phase) VALUES($id,$member,$payload,$fingerprint,$phase);";
            command.Parameters.AddWithValue("$id", intent.OperationId.ToString("D"));
            command.Parameters.AddWithValue("$payload", payload);
            command.Parameters.AddWithValue("$fingerprint", SHA256.HashData(payload));
            command.Parameters.AddWithValue("$phase", (int)record.Phase);
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            transaction.Commit();
        }
        finally { _gate.Release(); }
    }
}
