using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MirrorPulse.Core.Contracts;

namespace MirrorPulse.Core.State;

/// <summary>The confirmed local release and original public address of an online-only file.</summary>
internal sealed record MirrorPulseReleasedPlaceholderReference(Guid RemovalOperationId, string PlanSha256, Guid PublicationId,
    Guid ParentMemberId, InstanceId InstanceId, string RootKey, Guid OriginalItemId,
    string OriginalRemoteId, string OriginalRevision);

public sealed partial class MirrorPulseProductCatalog
{
    // The Cloud Files maintenance owner has verified native absence, alongside the
    // original tree and remote version. This commits only the local membership effect.
    internal async Task<MirrorPulseNamespaceRetirement> RecordReleasedPlaceholderAsync(
        MirrorPulseNamespaceRetirementIntent intent, DateTimeOffset observedAt, CancellationToken token)
    {
        ValidateNamespaceRetirementIntent(intent);
        if (intent.ReleasedPlaceholder is not { } release || observedAt < intent.PreparedAt)
            throw new ArgumentException("A released file requires its original removal plan and observed absence.", nameof(intent));

        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            using SqliteTransaction transaction = _connection.BeginTransaction();
            var retained = await ReadNamespaceRetirementCoreAsync(intent.OperationId, transaction, token).ConfigureAwait(false);
            if (retained is not null)
            {
                if (retained.Intent != intent)
                    throw new InvalidOperationException("A local release cannot change its original operation.");
                transaction.Commit();
                return retained;
            }

            var member = await ReadNamespaceMemberCoreAsync(intent.MemberId, transaction, token).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The original online member is missing.");
            if (member.IsDirectory || member.RootId != intent.RootId || member.LocalObject != intent.LocalObject ||
                member.OwnerSid != intent.OwnerSid ||
                await ReadCompletedNamespaceRetirementForMemberCoreAsync(member.MemberId, transaction, token).ConfigureAwait(false))
                throw new InvalidOperationException("A local release requires the original registered file.");
            var location = await ReadNamespaceMemberLocationCoreAsync(member, transaction, token).ConfigureAwait(false);
            var identity = await ReadNamespaceMemberIdentityCoreAsync(member, transaction, token).ConfigureAwait(false);
            if (location.RelativePath != intent.RelativePath || location.ParentMemberId != release.ParentMemberId ||
                identity.ItemId != release.OriginalItemId || identity.RemoteId != release.OriginalRemoteId)
                throw new InvalidOperationException("The original file name or public identity changed.");
            await RequireNamespaceRetirableMemberAsync(member, transaction, token).ConfigureAwait(false);
            await RequireNamespaceMemberNameAsync(member, transaction, token).ConfigureAwait(false);
            await RequireNamespaceMoveRootUnfencedAsync(intent.RootId, null, transaction, token).ConfigureAwait(false);
            await RequireNoRegisteredDescendantsAsync(member.MemberId, transaction, token).ConfigureAwait(false);
            await RequireNotNamespaceTransferOwnerAsync(intent.OperationId, transaction, token).ConfigureAwait(false);

            await using var command = _connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM namespace_member_names
                WHERE member_id=$member AND parent_member_id=$parent AND child_name_key=$name;
                """;
            command.Parameters.AddWithValue("$member", intent.MemberId.ToString("D"));
            command.Parameters.AddWithValue("$parent", release.ParentMemberId.ToString("D"));
            command.Parameters.AddWithValue("$name", NamespaceMemberNameKey(intent.RelativePath));
            if (await command.ExecuteNonQueryAsync(token).ConfigureAwait(false) != 1)
                throw new InvalidDataException("The original local name was not released.");
            long epoch = await ReadNamespaceNameEpochCoreAsync(release.ParentMemberId, intent.RelativePath, transaction, token).ConfigureAwait(false);
            var outcome = new MirrorPulseNamespaceRetirement(intent.OperationId, intent, MirrorPulseNamespaceRetirementPhase.Completed,
                observedAt, observedAt)
            {
                StartedAt = intent.PreparedAt,
                StartedItemId = release.OriginalItemId,
                ReleasedSourceNameEpoch = epoch
            };
            ValidateReleasedPlaceholderRetirement(outcome);
            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(outcome, TopologyJsonOptions);
            if (payload.Length > 131_072) throw new ArgumentException("Release history exceeds its read limit.", nameof(intent));
            command.Parameters.Clear();
            command.CommandText = """
                INSERT INTO namespace_member_retirements(operation_id,member_id,payload,fingerprint,phase)
                VALUES($id,$member,$payload,$hash,$phase);
                """;
            command.Parameters.AddWithValue("$id", intent.OperationId.ToString("D"));
            command.Parameters.AddWithValue("$member", intent.MemberId.ToString("D"));
            command.Parameters.AddWithValue("$payload", payload);
            command.Parameters.AddWithValue("$hash", SHA256.HashData(payload));
            command.Parameters.AddWithValue("$phase", (int)outcome.Phase);
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            transaction.Commit();
            return outcome;
        }
        finally { _gate.Release(); }
    }

    private static void ValidateReleasedPlaceholderIntent(MirrorPulseNamespaceRetirementIntent intent)
    {
        if (intent.ReleasedPlaceholder is not { } release || intent.RemoteEntry is not null ||
            intent.TransferEntry is not null || intent.BatchOperationId is not null || intent.IsDirectory ||
            intent.OperationId == Guid.Empty || intent.MemberId == Guid.Empty || intent.RootId.Value == Guid.Empty ||
            intent.PreparedAt == default || intent.RelativePath.Length == 0 ||
            release.RemovalOperationId == Guid.Empty || release.RemovalOperationId == intent.OperationId ||
            release.PublicationId == Guid.Empty || release.PublicationId == intent.OperationId ||
            release.PublicationId == release.RemovalOperationId ||
            release.ParentMemberId == Guid.Empty || release.InstanceId.Value == Guid.Empty ||
            release.OriginalItemId == Guid.Empty || release.PlanSha256 is not { Length: 64 } ||
            !release.PlanSha256.All(char.IsAsciiHexDigitUpper) ||
            string.IsNullOrWhiteSpace(release.RootKey) || release.RootKey.Length > 16_384 ||
            string.IsNullOrWhiteSpace(release.OriginalRemoteId) || release.OriginalRemoteId.Length > 16_384 ||
            string.IsNullOrWhiteSpace(release.OriginalRevision) || release.OriginalRevision.Length > 16_384)
            throw new ArgumentException("The local-only online placeholder release is incomplete.", nameof(intent));
    }

    private static void ValidateReleasedPlaceholderRetirement(MirrorPulseNamespaceRetirement retirement)
    {
        if (retirement.Intent.ReleasedPlaceholder is not { } release)
        {
            if (retirement.ReleasedSourceNameEpoch is not null)
                throw new InvalidDataException("This retirement has no local release intent.");
            return;
        }
        if (retirement.Phase != MirrorPulseNamespaceRetirementPhase.Completed || retirement.ReleasedSourceNameEpoch is not >= 2 ||
            retirement.StartedItemId != release.OriginalItemId || retirement.StartedAt != retirement.Intent.PreparedAt ||
            retirement.NativeDeletedAt is null || retirement.NativeDeletedAt != retirement.CompletedAt ||
            retirement.TransferReceipt is not null || retirement.TransferSourceProjection is not null ||
            retirement.TransferSourceNameEpoch is not null || retirement.ExplicitSourceNameEpoch is not null ||
            retirement.RemoteSourceNameEpoch is not null)
            throw new InvalidDataException("The release lacks the original offline membership outcome.");
    }

    private async Task<MirrorPulseNamespaceRetirement> RequireReleasedPlaceholderGenerationAsync(
        MirrorPulseRemoteIdentityGeneration selection, SqliteTransaction transaction, CancellationToken token)
    {
        var owners = await ReadControlledRetirementGenerationsCoreAsync(selection.PreviousItemId, transaction, token).ConfigureAwait(false);
        if (owners.Count != 1 || owners[0].OperationId != selection.RetirementOperationId ||
            owners[0].Intent.ReleasedPlaceholder is not { } release)
            throw new InvalidOperationException("A remount successor requires its original local-only release.");
        var retirement = owners[0];
        if (retirement.Intent.RootId != selection.RootId || retirement.ReleasedSourceNameEpoch != selection.RetiredNameEpoch ||
            release.InstanceId != selection.InstanceId || release.RootKey != selection.RootKey ||
            release.OriginalItemId != selection.PreviousItemId || release.OriginalRemoteId != selection.PreviousRemoteId ||
            selection.SelectedAt < retirement.CompletedAt ||
            await HasRetiredFileTransferSourceAsync(selection.PreviousItemId, transaction, token).ConfigureAwait(false) ||
            (await ReadRemoteRetirementGenerationsCoreAsync(selection.PreviousItemId, transaction, token).ConfigureAwait(false)).Count != 0)
            throw new InvalidOperationException("A remount cannot select a successor from another release or deletion.");
        return retirement;
    }

    private async Task RequireReleasedPlaceholderNameAsync(MirrorPulseRemoteIdentityGeneration selection,
        SqliteTransaction transaction, CancellationToken token)
    {
        var release = await RequireReleasedPlaceholderGenerationAsync(selection, transaction, token).ConfigureAwait(false);
        if (await ReadNamespaceNameEpochCoreAsync(release.Intent.ReleasedPlaceholder!.ParentMemberId,
                release.Intent.RelativePath, transaction, token).ConfigureAwait(false) != selection.RetiredNameEpoch)
            throw new InvalidOperationException("The released name changed before remount.");
    }
}
