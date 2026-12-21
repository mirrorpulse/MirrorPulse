using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Sync;

namespace MirrorPulse.Core.State;

public enum MirrorPulseMutationState { Prepared, Executing, RemoteAccepted, Ambiguous, Acknowledged, Conflict, Superseded }
public enum MirrorPulseMutationOrigin { Journal, Rescan, CoalescedJournal, ConflictDecision }
/// <summary>Historical execution evidence; Prepared alone does not prove that a mutation was never dispatched.</summary>
public enum MirrorPulseMutationExecutionEvidence { Unknown, NeverStarted, Started }
public sealed record MirrorPulseMutationIntent(Guid OperationId, InstanceId InstanceId, string RootKey,
    MirrorPulseWorkerChangeKind Kind, string RelativePath, string? PreviousRelativePath, bool IsDirectory,
    string? ExpectedRevision, long? ContentLength, string? ContentSha256, MirrorPulseMutationOrigin Origin,
    MirrorPulseUploadBinding? UploadBinding = null,
    string? PreviousRootKey = null)
{
    /// <summary>The public journal object whose ordinary Delete owns this immutable intent.</summary>
    /// <remarks>Absent on historical intents; paths alone never establish generation ownership.</remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? JournalItemId { get; init; }
}
public sealed record MirrorPulseMutationRecord(MirrorPulseMutationIntent Intent, MirrorPulseMutationState State,
    string? AcceptedRevision, DateTimeOffset UpdatedAt,
    MirrorPulseMutationExecutionEvidence ExecutionEvidence = MirrorPulseMutationExecutionEvidence.Unknown,
    Guid? SupersededByPlanId = null);

public sealed partial class MirrorPulseProductCatalog
{
    public async Task<MirrorPulseMutationRecord> PrepareMutationAsync(MirrorPulseMutationIntent intent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (intent.Origin is MirrorPulseMutationOrigin.CoalescedJournal or MirrorPulseMutationOrigin.ConflictDecision)
            throw new InvalidOperationException("A product-owned effect requires its owning execution preparation.");
        if (intent.OperationId == Guid.Empty || intent.InstanceId.Value == Guid.Empty || string.IsNullOrWhiteSpace(intent.RootKey) || string.IsNullOrWhiteSpace(intent.RelativePath) ||
            !Enum.IsDefined(intent.Kind) || !Enum.IsDefined(intent.Origin) || intent.ContentLength < 0 ||
            (intent.ContentSha256 is not null && (intent.ContentSha256.Length != 64 || !intent.ContentSha256.All(Uri.IsHexDigit))))
            throw new ArgumentException("The mutation intent is invalid.", nameof(intent));
        if (!HasValidJournalItemId(intent))
            throw new ArgumentException("Only an ordinary journal Delete can retain a nonempty journal object ID.", nameof(intent));
        if (intent.UploadBinding is not null)
        {
            intent.UploadBinding.Validate();
            if (intent.IsDirectory || intent.Kind is not (MirrorPulseWorkerChangeKind.Create or MirrorPulseWorkerChangeKind.ContentUpdate) ||
                intent.ContentLength is null || intent.ContentSha256 is null)
                throw new ArgumentException("An upload binding requires a complete file-content intent.", nameof(intent));
        }
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(intent, TopologyJsonOptions);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await RequireNotJournalGroupOrConflictOwnerAsync(intent.OperationId, null, cancellationToken).ConfigureAwait(false);
            return await PrepareMutationCoreAsync(intent, payload, cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task RequireNotJournalGroupOrConflictOwnerAsync(Guid operationId, SqliteTransaction? transaction, CancellationToken token)
    {
        await using var ownership = _connection.CreateCommand();
        ownership.Transaction = transaction;
        ownership.CommandText = """
                    SELECT 1 FROM journal_coalescing_members WHERE operation_id=$operation
                    UNION ALL SELECT 1 FROM journal_coalescing_plans WHERE plan_id=$operation
                    UNION ALL SELECT 1 FROM conflict_deletion_members WHERE original_id=$operation
                    UNION ALL SELECT 1 FROM conflict_local_removal_members WHERE original_id=$operation UNION ALL SELECT 1 FROM conflict_keep_remote_members WHERE original_id=$operation
                    UNION ALL SELECT 1 FROM journal_coalescing_retries WHERE operation_id=$operation OR followup_operation_id=$operation
                    UNION ALL SELECT 1 FROM journal_coalescing_steps WHERE operation_id=$operation LIMIT 1;
                    """;
        ownership.Parameters.AddWithValue("$operation", operationId.ToString("D"));
        if (await ownership.ExecuteScalarAsync(token).ConfigureAwait(false) is not null)
            throw new InvalidOperationException("The operation ID belongs to an immutable coalescing or conflict plan.");
    }

    public async Task<MirrorPulseMutationRecord?> ReadMutationAsync(Guid operationId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { ThrowIfDisposed(); return await ReadMutationCoreAsync(operationId, cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<MirrorPulseMutationRecord>> ReadIncompleteMutationsAsync(CancellationToken cancellationToken = default)
    {
        var values = new List<MirrorPulseMutationRecord>();
        await AnyIncompleteMutationAsync(row =>
        {
            values.Add(row);
            return false;
        }, cancellationToken).ConfigureAwait(false);
        return values.AsReadOnly();
    }

    internal async Task<bool> AnyIncompleteMutationAsync(
        Func<MirrorPulseMutationRecord, bool> matches, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            return await AnyIncompleteMutationCoreAsync(matches, null, cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task<bool> AnyIncompleteMutationCoreAsync(Func<MirrorPulseMutationRecord, bool> matches,
        SqliteTransaction? transaction, CancellationToken cancellationToken)
    {
        await using var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT operation_id, payload, state, accepted_revision, updated_utc, execution_started,
                (SELECT plan_id FROM journal_coalescing_members WHERE operation_id=mutation_intents.operation_id),
                (SELECT plan_id FROM journal_coalescing_steps WHERE operation_id=mutation_intents.operation_id
                 UNION ALL SELECT plan_id FROM journal_coalescing_retries WHERE operation_id=mutation_intents.operation_id OR followup_operation_id=mutation_intents.operation_id)
            FROM mutation_intents WHERE state NOT IN ($acknowledged,$superseded) ORDER BY operation_id;
            """;
        command.Parameters.AddWithValue("$acknowledged", (int)MirrorPulseMutationState.Acknowledged);
        command.Parameters.AddWithValue("$superseded", (int)MirrorPulseMutationState.Superseded);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var mutation = DecodeMutation(Guid.Parse(reader.GetString(0)), (byte[])reader[1], reader.GetInt32(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetInt32(5),
                reader.IsDBNull(6) ? null : reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetString(7));
            if (matches(mutation)) return true;
        }
        return false;
    }

    public Task TransitionMutationAsync(Guid operationId, MirrorPulseMutationState from, MirrorPulseMutationState to,
        string? acceptedRevision = null, CancellationToken cancellationToken = default) =>
        TransitionMutationCoreAsync(operationId, from, to, acceptedRevision, requestNotSent: false, cancellationToken);

    internal Task RestoreUnsentMutationAsync(Guid operationId, CancellationToken cancellationToken) =>
        TransitionMutationCoreAsync(operationId, MirrorPulseMutationState.Executing, MirrorPulseMutationState.Prepared,
            acceptedRevision: null, requestNotSent: true, cancellationToken);

    private async Task TransitionMutationCoreAsync(Guid operationId, MirrorPulseMutationState from, MirrorPulseMutationState to,
        string? acceptedRevision, bool requestNotSent, CancellationToken cancellationToken)
    {
        if ((from, to) is not ((MirrorPulseMutationState.Prepared, MirrorPulseMutationState.Executing) or
            (MirrorPulseMutationState.Executing, MirrorPulseMutationState.RemoteAccepted or MirrorPulseMutationState.Ambiguous or MirrorPulseMutationState.Conflict or MirrorPulseMutationState.Prepared) or
            (MirrorPulseMutationState.Ambiguous, MirrorPulseMutationState.RemoteAccepted or MirrorPulseMutationState.Conflict) or
            (MirrorPulseMutationState.RemoteAccepted, MirrorPulseMutationState.RemoteAccepted or MirrorPulseMutationState.Acknowledged or MirrorPulseMutationState.Conflict)))
            throw new ArgumentException("The mutation transition is invalid.");
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await using var command = _connection.CreateCommand();
            command.CommandText = """
                UPDATE mutation_intents SET state=$to, accepted_revision=COALESCE($revision,accepted_revision),
                    updated_utc=$updated, execution_started=CASE WHEN $requestNotSent=1 THEN 0 WHEN $to=$executing THEN 1 ELSE execution_started END
                WHERE operation_id=$operation AND state=$from
                  AND ($requestNotSent=0 OR (execution_started=1 AND accepted_revision IS NULL))
                  AND NOT EXISTS (
                    SELECT 1 FROM original_directory_retirements WHERE operation_id=$operation
                    UNION ALL SELECT 1 FROM original_directory_plan_members WHERE operation_id=$operation
                    UNION ALL SELECT 1 FROM journal_directory_moves WHERE operation_id=$operation
                );
                """;
            command.Parameters.AddWithValue("$operation", operationId.ToString("D"));
            command.Parameters.AddWithValue("$from", (int)from);
            command.Parameters.AddWithValue("$to", (int)to);
            command.Parameters.AddWithValue("$executing", (int)MirrorPulseMutationState.Executing);
            command.Parameters.AddWithValue("$requestNotSent", requestNotSent);
            command.Parameters.AddWithValue("$revision", (object?)acceptedRevision ?? DBNull.Value);
            command.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("The mutation state changed before its transition.");
        }
        finally { _gate.Release(); }
    }

    private async Task<MirrorPulseMutationRecord> PrepareMutationCoreAsync(MirrorPulseMutationIntent intent, byte[] payload,
        CancellationToken cancellationToken, SqliteTransaction? transaction = null)
    {
        await RequireNotNamespaceTransferOwnerAsync(intent.OperationId, transaction, cancellationToken).ConfigureAwait(false);
        await using var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO mutation_intents (operation_id, payload, state, accepted_revision, updated_utc, execution_started)
            VALUES ($operation, $payload, $state, NULL, $updated, 0) ON CONFLICT(operation_id) DO NOTHING;
            """;
        command.Parameters.AddWithValue("$operation", intent.OperationId.ToString("D"));
        command.Parameters.AddWithValue("$payload", payload);
        command.Parameters.AddWithValue("$state", (int)MirrorPulseMutationState.Prepared);
        command.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        MirrorPulseMutationRecord record = await ReadMutationCoreAsync(intent.OperationId, cancellationToken, transaction).ConfigureAwait(false)
            ?? throw new InvalidDataException("The prepared mutation disappeared.");
        if (!JsonSerializer.SerializeToUtf8Bytes(record.Intent, TopologyJsonOptions).AsSpan().SequenceEqual(payload))
            throw new InvalidDataException("A mutation operation ID was reused with different intent.");
        return record;
    }

    private async Task<MirrorPulseMutationRecord?> ReadMutationCoreAsync(Guid operationId, CancellationToken cancellationToken,
        SqliteTransaction? transaction = null)
    {
        await using var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT payload,state,accepted_revision,updated_utc,execution_started,
                (SELECT plan_id FROM journal_coalescing_members WHERE operation_id=$operation),
                (SELECT plan_id FROM journal_coalescing_steps WHERE operation_id=$operation
                 UNION ALL SELECT plan_id FROM journal_coalescing_retries WHERE operation_id=$operation OR followup_operation_id=$operation)
            FROM mutation_intents WHERE operation_id=$operation;
            """;
        command.Parameters.AddWithValue("$operation", operationId.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? DecodeMutation(operationId, (byte[])reader[0], reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetInt32(4), reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6)) : null;
    }

    private static MirrorPulseMutationRecord DecodeMutation(Guid operationId, byte[] payload, int state, string? revision, string updated,
        int? executionStarted, string? supersededByPlanId, string? coalescingExecutionOwner = null)
    {
        MirrorPulseMutationIntent intent = JsonSerializer.Deserialize<MirrorPulseMutationIntent>(payload, TopologyJsonOptions)
            ?? throw new InvalidDataException("The mutation intent is empty.");
        Guid? supersedingPlan = supersededByPlanId is null ? null :
            Guid.TryParse(supersededByPlanId, out Guid parsed) && parsed != Guid.Empty ? parsed :
                throw new InvalidDataException("The mutation has an invalid coalescing owner.");
        if (intent.OperationId != operationId || !HasValidJournalItemId(intent) || !Enum.IsDefined(intent.Origin) || !Enum.IsDefined((MirrorPulseMutationState)state) || executionStarted is not (null or 0 or 1) ||
            (intent.Origin == MirrorPulseMutationOrigin.CoalescedJournal) != (coalescingExecutionOwner is not null) ||
            coalescingExecutionOwner is not null && (!Guid.TryParse(coalescingExecutionOwner, out Guid owner) || owner == Guid.Empty || supersedingPlan is not null) ||
            executionStarted == 0 && state is not ((int)MirrorPulseMutationState.Prepared or (int)MirrorPulseMutationState.Superseded) ||
            (state == (int)MirrorPulseMutationState.Superseded) != (supersedingPlan is not null) ||
            state == (int)MirrorPulseMutationState.Superseded && executionStarted != 0)
            throw new InvalidDataException("The mutation intent has invalid identity or state.");
        return new(intent, (MirrorPulseMutationState)state, revision, DateTimeOffset.Parse(updated, CultureInfo.InvariantCulture),
            executionStarted switch
            {
                0 => MirrorPulseMutationExecutionEvidence.NeverStarted,
                1 => MirrorPulseMutationExecutionEvidence.Started,
                _ => MirrorPulseMutationExecutionEvidence.Unknown,
            }, supersedingPlan);
    }

    private static bool HasValidJournalItemId(MirrorPulseMutationIntent intent) => intent.JournalItemId is null ||
        intent.JournalItemId != Guid.Empty && intent.Origin == MirrorPulseMutationOrigin.Journal && intent.Kind == MirrorPulseWorkerChangeKind.Delete;
}
