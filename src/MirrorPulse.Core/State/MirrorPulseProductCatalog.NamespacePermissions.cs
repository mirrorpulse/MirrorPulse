using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using MirrorPulse.Core.Contracts;

namespace MirrorPulse.Core.State;

/// <summary>The original object and access descriptor, captured before MP first changes its DACL.</summary>
/// <remarks>RelativePath and RootId describe the capture location; later moves never rewrite this baseline.</remarks>
public sealed record MirrorPulseNamespacePermissionBaseline(Guid EvidenceId, RootId? RootId,
    MirrorPulseLocalFileBinding LocalObject, string RelativePath, bool IsDirectory,
    string OwnerSid, string OriginalDacl, DateTimeOffset CapturedAt);

public enum MirrorPulseNamespacePermissionChangeKind { Protect, RotateRole, Restore, ReplacementProjection }
public enum MirrorPulseNamespacePermissionPhase { Prepared, Applied, Verified, RecoveryRequired }
public enum MirrorPulseNamespacePermissionRecoveryReason
{
    ObjectChanged, OwnerChanged, DaclChanged, ReparsePoint, AccessDenied, Interrupted, Failed,
}

/// <summary>An immutable per-object DACL change, not authorization to mutate the namespace.</summary>
public sealed record MirrorPulseNamespacePermissionIntent(Guid OperationId, Guid EvidenceId,
    MirrorPulseLocalFileBinding LocalObject, RootId? RootId, string RelativePath,
    MirrorPulseNamespacePermissionChangeKind Kind, string RoleSid, string ExpectedDacl,
    string TargetDacl, DateTimeOffset PreparedAt)
{
    /// <summary>Verify the captured descriptor in place, or return a legacy managed descriptor to its exact baseline.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PreserveOriginalAccess { get; init; }

    /// <summary>The completed product relocation at which this later permission change was admitted.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MirrorPulseNamespacePermissionRelocation? Relocation { get; init; }

    /// <summary>References the retained before-scope action instead of claiming a new native preparation.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MirrorPulseNamespaceReplacementPermissionReference? ReplacementProjection { get; init; }
}

/// <summary>Retains a permission epoch's registered member and completed move without changing its original capture.</summary>
public sealed record MirrorPulseNamespacePermissionRelocation(Guid MemberId, Guid CompletedMoveOperationId);

/// <summary>Pairs the original object evidence with its immutable permission intent.</summary>
public sealed record MirrorPulseNamespacePermissionPreparation(MirrorPulseNamespacePermissionBaseline Baseline,
    MirrorPulseNamespacePermissionIntent Intent);

/// <summary>A separate read of the same object's owner and access descriptor after application.</summary>
public sealed record MirrorPulseNamespacePermissionVerification(MirrorPulseLocalFileBinding LocalObject,
    string OwnerSid, string Dacl, DateTimeOffset ObservedAt);

/// <summary>One object's retained application facts. Verified does not imply that a subtree is protected.</summary>
public sealed record MirrorPulseNamespacePermissionChange(MirrorPulseNamespacePermissionIntent Intent,
    MirrorPulseNamespacePermissionPhase Phase, DateTimeOffset? AppliedAt = null,
    MirrorPulseNamespacePermissionVerification? Verification = null,
    MirrorPulseNamespacePermissionRecoveryReason? RecoveryReason = null);

public sealed partial class MirrorPulseProductCatalog
{
    /// <summary>Atomically retains the original evidence and change intent before an ACL write.</summary>
    /// <remarks>The Windows coordinator must validate actual scope, handles, reparse state and policy first.</remarks>
    public async Task<MirrorPulseNamespacePermissionChange> PrepareNamespacePermissionChangeAsync(
        MirrorPulseNamespacePermissionBaseline baseline, MirrorPulseNamespacePermissionIntent intent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(intent);
        return (await PrepareNamespacePermissionChangesAsync([new(baseline, intent)], cancellationToken).ConfigureAwait(false))[0];
    }

    /// <summary>Retains a bounded batch of original evidence and intents in one SQLite transaction.</summary>
    /// <remarks>
    /// This method performs no permission write. A batch is not a complete tree manifest or
    /// authorization to apply it. The owner must seal all required batches before changing any
    /// parent inheritance. Failure rolls back new records while preserving earlier owned history.
    /// </remarks>
    public async Task<IReadOnlyList<MirrorPulseNamespacePermissionChange>> PrepareNamespacePermissionChangesAsync(
        IReadOnlyList<MirrorPulseNamespacePermissionPreparation> preparations, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preparations);
        if (preparations.Count is 0 or > 4096)
            throw new ArgumentException("The permission preparation batch must contain between 1 and 4096 objects.", nameof(preparations));
        MirrorPulseNamespacePermissionPreparation[] captured = preparations.ToArray();
        var objects = new HashSet<MirrorPulseLocalFileBinding>();
        var operations = new HashSet<Guid>();
        foreach (MirrorPulseNamespacePermissionPreparation preparation in captured)
        {
            ArgumentNullException.ThrowIfNull(preparation);
            MirrorPulseNamespacePermissionBaseline baseline = preparation.Baseline;
            MirrorPulseNamespacePermissionIntent intent = preparation.Intent;
            ArgumentNullException.ThrowIfNull(baseline);
            ArgumentNullException.ThrowIfNull(intent);
            ValidatePermissionBaseline(baseline);
            ValidatePermissionIntent(intent);
            if (intent.PreserveOriginalAccess && intent.TargetDacl != baseline.OriginalDacl)
                throw new ArgumentException("Preservation requires the exact captured access descriptor.");
            if (intent.ReplacementProjection is not null)
                throw new InvalidOperationException("Replacement projection is recorded only by the replacement completion transaction.");
            if (baseline.EvidenceId != intent.EvidenceId || baseline.LocalObject != intent.LocalObject ||
                intent.PreparedAt < baseline.CapturedAt)
                throw new ArgumentException("The permission intent does not refer to its original object evidence.");
            if (!objects.Add(baseline.LocalObject) || !operations.Add(intent.OperationId))
                throw new ArgumentException("A permission preparation batch cannot repeat an object or operation.", nameof(preparations));
        }
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            using SqliteTransaction transaction = _connection.BeginTransaction();
            var changes = new List<MirrorPulseNamespacePermissionChange>(captured.Length);
            foreach (MirrorPulseNamespacePermissionPreparation preparation in captured)
                changes.Add(await PrepareNamespacePermissionChangeCoreAsync(preparation.Baseline, preparation.Intent,
                    transaction, cancellationToken).ConfigureAwait(false));
            transaction.Commit();
            return changes.AsReadOnly();
        }
        finally { _gate.Release(); }
    }

    private async Task<MirrorPulseNamespacePermissionChange> PrepareNamespacePermissionChangeCoreAsync(
        MirrorPulseNamespacePermissionBaseline baseline, MirrorPulseNamespacePermissionIntent intent,
        SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        await ValidatePermissionTreeAdmissionAsync(baseline, intent, transaction, cancellationToken).ConfigureAwait(false);
        MirrorPulseNamespacePermissionBaseline? retained = await ReadPermissionBaselineCoreAsync(
            baseline.EvidenceId, cancellationToken, transaction).ConfigureAwait(false);
        if (retained is not null && retained != baseline)
            throw new InvalidOperationException("The original permission evidence is immutable.");
        MirrorPulseNamespacePermissionChange? replay = await ReadPermissionChangeCoreAsync(
            intent.OperationId, cancellationToken, transaction).ConfigureAwait(false);
        if (replay is not null)
        {
            if (retained is null || replay.Intent != intent)
                throw new InvalidOperationException("A permission operation cannot adopt different evidence.");
            return replay;
        }
        await ValidatePermissionMemberLocationAsync(baseline, intent, current: true, transaction, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<MirrorPulseNamespacePermissionChange> history = await ReadPermissionChangesCoreAsync(
            baseline.EvidenceId, cancellationToken, transaction).ConfigureAwait(false);
        if (history.Any(change => change.Phase != MirrorPulseNamespacePermissionPhase.Verified))
            throw new InvalidOperationException("The object has an unresolved permission change.");
        MirrorPulseNamespacePermissionChange? previous = history.Count == 0 ? null : history[^1];
        if (previous is null && (intent.RootId != baseline.RootId || intent.RelativePath != baseline.RelativePath))
            throw new InvalidOperationException("Initial protection requires the original capture location.");
        if (intent.ExpectedDacl != (previous?.Verification!.Dacl ?? baseline.OriginalDacl) ||
            previous is not null && intent.PreparedAt < previous.Verification!.ObservedAt)
            throw new InvalidOperationException("The expected DACL does not follow the retained verified history.");
        switch (intent.Kind)
        {
            case MirrorPulseNamespacePermissionChangeKind.Protect:
                if (previous is not null && previous.Intent.Kind != MirrorPulseNamespacePermissionChangeKind.Restore)
                    throw new InvalidOperationException("An already protected object requires a role rotation.");
                break;
            case MirrorPulseNamespacePermissionChangeKind.RotateRole:
                if (previous is null || previous.Intent.Kind == MirrorPulseNamespacePermissionChangeKind.Restore ||
                    previous.Intent.RoleSid == intent.RoleSid)
                    throw new InvalidOperationException("Role rotation requires verified protection and a new role.");
                break;
            case MirrorPulseNamespacePermissionChangeKind.Restore:
                if (previous is null || previous.Intent.Kind == MirrorPulseNamespacePermissionChangeKind.Restore ||
                    previous.Intent.RoleSid != intent.RoleSid || intent.TargetDacl != baseline.OriginalDacl)
                    throw new InvalidOperationException("Restoration requires the owned DACL and exact original evidence.");
                break;
        }
        if (retained is null)
        {
            await using (SqliteCommand born = _connection.CreateCommand())
            {
                born.Transaction = transaction;
                born.CommandText = """
                    SELECT 1 FROM namespace_birth_observations
                    WHERE volume_serial=$volume AND sync_root_file_id=$sync AND local_file_id=$file
                    UNION ALL
                    SELECT 1 FROM namespace_birth_conversions
                    WHERE volume_serial=$volume AND sync_root_file_id=$sync AND local_file_id=$file;
                    """;
                AddNamespaceBirthBindingParameters(born, baseline.LocalObject);
                if (await born.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null)
                    throw new InvalidOperationException("A protected birth descriptor cannot become pre-protection original evidence.");
            }
            await using SqliteCommand insert = _connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                    INSERT INTO namespace_permission_baselines
                        (evidence_id, volume_serial, sync_root_file_id, local_file_id, payload)
                    VALUES ($evidence, $volume, $sync, $file, $payload)
                    ON CONFLICT(volume_serial, sync_root_file_id, local_file_id) DO NOTHING;
                    """;
            insert.Parameters.AddWithValue("$evidence", baseline.EvidenceId.ToString("D"));
            insert.Parameters.AddWithValue("$volume", baseline.LocalObject.VolumeSerialNumber.ToString(CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("$sync", baseline.LocalObject.SyncRootFileId.ToString("D"));
            insert.Parameters.AddWithValue("$file", baseline.LocalObject.LocalFileId.ToString("D"));
            insert.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(baseline, TopologyJsonOptions));
            if (await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("This object already has original permission evidence.");
        }
        var change = new MirrorPulseNamespacePermissionChange(intent, MirrorPulseNamespacePermissionPhase.Prepared);
        await WritePermissionChangeCoreAsync(change, cancellationToken, transaction, insert: true).ConfigureAwait(false);
        return change;
    }

    public async Task<MirrorPulseNamespacePermissionBaseline?> ReadNamespacePermissionBaselineAsync(Guid evidenceId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { ThrowIfDisposed(); return await ReadPermissionBaselineCoreAsync(evidenceId, cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    /// <summary>Reads one original object's history without scanning unrelated permission records.</summary>
    public async Task<IReadOnlyList<MirrorPulseNamespacePermissionChange>> ReadNamespacePermissionObjectHistoryAsync(
        Guid evidenceId, CancellationToken cancellationToken = default)
    {
        if (evidenceId == Guid.Empty) throw new ArgumentException("Original evidence is required.", nameof(evidenceId));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { ThrowIfDisposed(); return await ReadPermissionChangesCoreAsync(evidenceId, cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    public async Task<MirrorPulseNamespacePermissionChange?> ReadNamespacePermissionChangeAsync(Guid operationId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { ThrowIfDisposed(); return await ReadPermissionChangeCoreAsync(operationId, cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    /// <summary>Reads an owned intent only after rechecking durable permission capture admission.</summary>
    /// <remarks>
    /// This also fences intents prepared before a capture or a process restart. The Host must
    /// serialize capture creation with runtime admission and drain already accepted operations;
    /// this transaction cannot exclude a concurrent native write on its own.
    /// </remarks>
    public async Task<MirrorPulseNamespacePermissionChange> ReadNamespacePermissionChangeForApplicationAsync(
        Guid operationId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            using SqliteTransaction transaction = _connection.BeginTransaction();
            MirrorPulseNamespacePermissionChange change = await ReadPermissionChangeCoreAsync(
                operationId, cancellationToken, transaction).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The owned permission intent is missing.");
            MirrorPulseNamespacePermissionBaseline baseline = await ReadPermissionBaselineCoreAsync(
                change.Intent.EvidenceId, cancellationToken, transaction).ConfigureAwait(false)
                ?? throw new InvalidDataException("The original permission evidence is missing.");
            await ValidatePermissionTreeAdmissionAsync(baseline, change.Intent, transaction, cancellationToken).ConfigureAwait(false);
            await ValidatePermissionMemberLocationAsync(baseline, change.Intent, current: true, transaction, cancellationToken).ConfigureAwait(false);
            transaction.Commit();
            return change;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Returns retained changes in preparation order, including unresolved recovery records.</summary>
    public async Task<IReadOnlyList<MirrorPulseNamespacePermissionChange>> ReadNamespacePermissionChangesAsync(
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { ThrowIfDisposed(); return await ReadPermissionChangesCoreAsync(null, cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    /// <summary>Reads one original object's latest historical change without enumerating its history.</summary>
    public async Task<MirrorPulseNamespacePermissionChange?> ReadLatestNamespacePermissionChangeAsync(Guid evidenceId,
        CancellationToken cancellationToken = default)
    {
        if (evidenceId == Guid.Empty) throw new ArgumentException("Original permission evidence is required.", nameof(evidenceId));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { ThrowIfDisposed(); return await ReadLatestPermissionChangeCoreAsync(evidenceId, cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private async Task<MirrorPulseNamespacePermissionChange?> ReadLatestPermissionChangeCoreAsync(Guid evidenceId,
        CancellationToken token, SqliteTransaction? transaction = null)
    {
        await using SqliteCommand query = _connection.CreateCommand();
        query.Transaction = transaction;
        query.CommandText = PermissionChangeQuery + " WHERE c.evidence_id=$id ORDER BY c.rowid DESC LIMIT 1;";
        query.Parameters.AddWithValue("$id", evidenceId.ToString("D"));
        await using SqliteDataReader reader = await query.ExecuteReaderAsync(token).ConfigureAwait(false);
        var change = await reader.ReadAsync(token).ConfigureAwait(false) ? ReadPermissionChange(reader) : null;
        await reader.DisposeAsync().ConfigureAwait(false);
        if (change is not null) await ValidateReplacementPermissionProjectionAsync(change, transaction, token).ConfigureAwait(false);
        return change;
    }

    /// <summary>Retains an application fact; a later independent read is still required.</summary>
    public async Task<MirrorPulseNamespacePermissionChange> RecordNamespacePermissionApplicationAsync(Guid operationId,
        MirrorPulseLocalFileBinding localObject, DateTimeOffset appliedAt, CancellationToken cancellationToken = default)
    {
        ValidatePermissionBinding(localObject);
        if (appliedAt == default) throw new ArgumentException("The application time is missing.", nameof(appliedAt));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            MirrorPulseNamespacePermissionChange change = await ReadPermissionChangeCoreAsync(operationId, cancellationToken).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The permission change is not registered.");
            if (change.Intent.LocalObject != localObject || appliedAt < change.Intent.PreparedAt)
                throw new InvalidOperationException("The application does not match the original object and intent.");
            if (change.AppliedAt is not null)
            {
                if (change.AppliedAt != appliedAt || change.Phase == MirrorPulseNamespacePermissionPhase.RecoveryRequired)
                    throw new InvalidOperationException("The retained permission application cannot be rewritten.");
                return change;
            }
            if (change.Phase != MirrorPulseNamespacePermissionPhase.Prepared)
                throw new InvalidOperationException("The permission change requires recovery.");
            var applied = change with { Phase = MirrorPulseNamespacePermissionPhase.Applied, AppliedAt = appliedAt };
            await WritePermissionChangeCoreAsync(applied, cancellationToken).ConfigureAwait(false);
            return applied;
        }
        finally { _gate.Release(); }
    }

    public async Task<MirrorPulseNamespacePermissionChange> VerifyNamespacePermissionChangeAsync(Guid operationId,
        MirrorPulseNamespacePermissionVerification verification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(verification);
        ValidatePermissionBinding(verification.LocalObject);
        ValidatePermissionSid(verification.OwnerSid, role: false);
        ValidatePermissionDacl(verification.Dacl);
        if (verification.ObservedAt == default) throw new ArgumentException("The verification time is missing.", nameof(verification));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            MirrorPulseNamespacePermissionChange change = await ReadPermissionChangeCoreAsync(operationId, cancellationToken).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The permission change is not registered.");
            MirrorPulseNamespacePermissionBaseline baseline = await ReadPermissionBaselineCoreAsync(change.Intent.EvidenceId,
                cancellationToken).ConfigureAwait(false) ?? throw new InvalidDataException("The original permission evidence is missing.");
            if (change.AppliedAt is null || verification.ObservedAt < change.AppliedAt ||
                verification.LocalObject != baseline.LocalObject || verification.OwnerSid != baseline.OwnerSid ||
                !MirrorPulseNamespacePermissionDescriptor.MatchesNativeReadback(change.Intent.TargetDacl, verification.Dacl))
                throw new InvalidOperationException("The permission verification does not match the retained application and original object.");
            if (change.Phase == MirrorPulseNamespacePermissionPhase.Verified)
            {
                if (change.Verification != verification)
                    throw new InvalidOperationException("The retained permission verification is immutable.");
                return change;
            }
            if (change.Phase != MirrorPulseNamespacePermissionPhase.Applied)
                throw new InvalidOperationException("The permission change requires recovery.");
            var verified = change with { Phase = MirrorPulseNamespacePermissionPhase.Verified, Verification = verification };
            await WritePermissionChangeCoreAsync(verified, cancellationToken).ConfigureAwait(false);
            return verified;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Fences an unresolved change without replacing any original or application evidence.</summary>
    public async Task<MirrorPulseNamespacePermissionChange> RequireNamespacePermissionRecoveryAsync(Guid operationId,
        MirrorPulseNamespacePermissionRecoveryReason reason, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(reason)) throw new ArgumentOutOfRangeException(nameof(reason));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            MirrorPulseNamespacePermissionChange change = await ReadPermissionChangeCoreAsync(operationId, cancellationToken).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The permission change is not registered.");
            if (change.Phase == MirrorPulseNamespacePermissionPhase.Verified)
                throw new InvalidOperationException("A later observation cannot rewrite a historical verified change.");
            if (change.Phase == MirrorPulseNamespacePermissionPhase.RecoveryRequired)
            {
                if (change.RecoveryReason != reason) throw new InvalidOperationException("The recovery evidence is immutable.");
                return change;
            }
            var recovery = change with { Phase = MirrorPulseNamespacePermissionPhase.RecoveryRequired, RecoveryReason = reason };
            await WritePermissionChangeCoreAsync(recovery, cancellationToken).ConfigureAwait(false);
            return recovery;
        }
        finally { _gate.Release(); }
    }

    private async Task<MirrorPulseNamespacePermissionBaseline?> ReadPermissionBaselineCoreAsync(Guid evidenceId,
        CancellationToken token, SqliteTransaction? transaction = null)
    {
        token.ThrowIfCancellationRequested();
        var history = transaction is null ? null : _namespaceHistoryReads.GetOrCreateValue(transaction);
        if (history?.PermissionBaselines.TryGetValue(evidenceId, out var retained) == true) return retained;
        await using SqliteCommand query = _connection.CreateCommand();
        query.Transaction = transaction;
        query.CommandText = "SELECT payload, volume_serial, sync_root_file_id, local_file_id FROM namespace_permission_baselines WHERE evidence_id=$id;";
        query.Parameters.AddWithValue("$id", evidenceId.ToString("D"));
        await using SqliteDataReader reader = await query.ExecuteReaderAsync(token).ConfigureAwait(false);
        if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
        var baseline = ReadPermissionBaseline(reader, evidenceId, 0);
        history?.PermissionBaselines.Add(evidenceId, baseline);
        return baseline;
    }

    private static MirrorPulseNamespacePermissionBaseline ReadPermissionBaseline(SqliteDataReader reader, Guid evidenceId, int offset)
    {
        if (reader.IsDBNull(offset)) throw new InvalidDataException("The original permission evidence is missing.");
        var baseline = JsonSerializer.Deserialize<MirrorPulseNamespacePermissionBaseline>(reader.GetString(offset), TopologyJsonOptions)
            ?? throw new InvalidDataException("The permission baseline is invalid.");
        ValidatePermissionBaseline(baseline);
        if (baseline.EvidenceId != evidenceId ||
            baseline.LocalObject.VolumeSerialNumber.ToString(CultureInfo.InvariantCulture) != reader.GetString(offset + 1) ||
            baseline.LocalObject.SyncRootFileId.ToString("D") != reader.GetString(offset + 2) || baseline.LocalObject.LocalFileId.ToString("D") != reader.GetString(offset + 3))
            throw new InvalidDataException("The permission baseline's object index does not match its evidence.");
        return baseline;
    }

    private async Task<MirrorPulseNamespacePermissionChange?> ReadPermissionChangeCoreAsync(Guid operationId,
        CancellationToken token, SqliteTransaction? transaction = null)
    {
        token.ThrowIfCancellationRequested();
        var history = transaction is null ? null : _namespaceHistoryReads.GetOrCreateValue(transaction);
        if (history?.VerifiedPermissionRows.TryGetValue(operationId, out var retained) == true)
        {
            await ValidateReplacementPermissionProjectionAsync(retained, transaction, token).ConfigureAwait(false);
            return retained;
        }
        await using SqliteCommand query = _connection.CreateCommand();
        query.Transaction = transaction;
        query.CommandText = PermissionChangeQuery + " WHERE c.operation_id=$id;";
        query.Parameters.AddWithValue("$id", operationId.ToString("D"));
        await using SqliteDataReader reader = await query.ExecuteReaderAsync(token).ConfigureAwait(false);
        var change = await reader.ReadAsync(token).ConfigureAwait(false) ? ReadPermissionChange(reader) : null;
        await reader.DisposeAsync().ConfigureAwait(false);
        if (change is not null) await ValidateReplacementPermissionProjectionAsync(change, transaction, token).ConfigureAwait(false);
        if (change?.Phase == MirrorPulseNamespacePermissionPhase.Verified) history?.VerifiedPermissionRows.Add(operationId, change);
        return change;
    }

    private async Task<IReadOnlyList<MirrorPulseNamespacePermissionChange>> ReadPermissionChangesCoreAsync(Guid? evidenceId,
        CancellationToken token, SqliteTransaction? transaction = null)
    {
        await using SqliteCommand query = _connection.CreateCommand();
        query.Transaction = transaction;
        query.CommandText = PermissionChangeQuery +
            (evidenceId is null ? string.Empty : " WHERE c.evidence_id=$id") + " ORDER BY c.rowid;";
        if (evidenceId is not null) query.Parameters.AddWithValue("$id", evidenceId.Value.ToString("D"));
        await using SqliteDataReader reader = await query.ExecuteReaderAsync(token).ConfigureAwait(false);
        var changes = new List<MirrorPulseNamespacePermissionChange>();
        while (await reader.ReadAsync(token).ConfigureAwait(false)) changes.Add(ReadPermissionChange(reader));
        await reader.DisposeAsync().ConfigureAwait(false);
        foreach (var change in changes) await ValidateReplacementPermissionProjectionAsync(change, transaction, token).ConfigureAwait(false);
        return changes.AsReadOnly();
    }

    private static MirrorPulseNamespacePermissionChange ReadPermissionChange(SqliteDataReader reader)
    {
        var change = JsonSerializer.Deserialize<MirrorPulseNamespacePermissionChange>(reader.GetString(3), TopologyJsonOptions)
            ?? throw new InvalidDataException("The permission change is invalid.");
        ValidatePermissionIntent(change.Intent);
        MirrorPulseNamespacePermissionBaseline baseline = ReadPermissionBaseline(reader, change.Intent.EvidenceId, 4);
        if (change.Intent.OperationId.ToString("D") != reader.GetString(0) || change.Intent.EvidenceId.ToString("D") != reader.GetString(1) ||
            change.Intent.LocalObject != baseline.LocalObject || change.Intent.PreparedAt < baseline.CapturedAt ||
            change.Intent.PreserveOriginalAccess && change.Intent.TargetDacl != baseline.OriginalDacl ||
            (int)change.Phase != reader.GetInt32(2) || !Enum.IsDefined(change.Phase) ||
            change.AppliedAt is not null && change.AppliedAt < change.Intent.PreparedAt ||
            change.Phase == MirrorPulseNamespacePermissionPhase.Prepared && (change.AppliedAt is not null || change.Verification is not null) ||
            change.Phase == MirrorPulseNamespacePermissionPhase.Applied && (change.AppliedAt is null || change.Verification is not null) ||
            change.Phase == MirrorPulseNamespacePermissionPhase.Verified && (change.AppliedAt is null || change.Verification is null) ||
            (change.Phase == MirrorPulseNamespacePermissionPhase.RecoveryRequired) != (change.RecoveryReason is not null) ||
            change.RecoveryReason is not null && !Enum.IsDefined(change.RecoveryReason.Value))
            throw new InvalidDataException("The permission change's retained state is inconsistent.");
        if (change.Verification is not null && (change.Verification.LocalObject != change.Intent.LocalObject || change.Verification.OwnerSid != baseline.OwnerSid ||
            !MirrorPulseNamespacePermissionDescriptor.MatchesNativeReadback(change.Intent.TargetDacl, change.Verification.Dacl) ||
            change.Verification.ObservedAt < change.AppliedAt))
            throw new InvalidDataException("The permission verification does not match its original intent.");
        if (change.Verification is not null)
        {
            ValidatePermissionSid(change.Verification.OwnerSid, role: false);
            ValidatePermissionDacl(change.Verification.Dacl);
        }
        return change;
    }

    private const string PermissionChangeQuery = """
        SELECT c.operation_id, c.evidence_id, c.phase, c.payload,
            b.payload, b.volume_serial, b.sync_root_file_id, b.local_file_id
        FROM namespace_permission_changes c
        LEFT JOIN namespace_permission_baselines b ON b.evidence_id=c.evidence_id
        """;

    private async Task WritePermissionChangeCoreAsync(MirrorPulseNamespacePermissionChange change, CancellationToken token,
        SqliteTransaction? transaction = null, bool insert = false)
    {
        if (transaction is not null && _namespaceHistoryReads.TryGetValue(transaction, out var history))
            history.VerifiedPermissionRows.Remove(change.Intent.OperationId);
        await using SqliteCommand command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = insert
            ? "INSERT INTO namespace_permission_changes(operation_id,evidence_id,phase,payload) VALUES($id,$evidence,$phase,$payload);"
            : "UPDATE namespace_permission_changes SET phase=$phase,payload=$payload WHERE operation_id=$id AND evidence_id=$evidence;";
        command.Parameters.AddWithValue("$id", change.Intent.OperationId.ToString("D"));
        command.Parameters.AddWithValue("$evidence", change.Intent.EvidenceId.ToString("D"));
        command.Parameters.AddWithValue("$phase", (int)change.Phase);
        command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(change, TopologyJsonOptions));
        if (await command.ExecuteNonQueryAsync(token).ConfigureAwait(false) != 1)
            throw new InvalidDataException("The permission change could not be retained.");
    }

    private static void ValidatePermissionBaseline(MirrorPulseNamespacePermissionBaseline baseline)
    {
        ValidatePermissionBinding(baseline.LocalObject);
        ValidatePermissionLocation(baseline.RootId, baseline.RelativePath, baseline.LocalObject);
        ValidatePermissionSid(baseline.OwnerSid, role: false);
        ValidatePermissionDacl(baseline.OriginalDacl);
        if (baseline.EvidenceId == Guid.Empty || baseline.CapturedAt == default || baseline.RelativePath.Length == 0 && !baseline.IsDirectory)
            throw new ArgumentException("The original permission evidence is incomplete.");
    }

    private static void ValidatePermissionIntent(MirrorPulseNamespacePermissionIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ValidatePermissionBinding(intent.LocalObject);
        ValidatePermissionLocation(intent.RootId, intent.RelativePath, intent.LocalObject);
        ValidatePermissionSid(intent.RoleSid, role: true);
        ValidatePermissionDacl(intent.ExpectedDacl);
        ValidatePermissionDacl(intent.TargetDacl);
        if (intent.OperationId == Guid.Empty || intent.EvidenceId == Guid.Empty || intent.PreparedAt == default || !Enum.IsDefined(intent.Kind) ||
            !intent.PreserveOriginalAccess && intent.ExpectedDacl == intent.TargetDacl ||
            intent.PreserveOriginalAccess && intent.Kind is not (MirrorPulseNamespacePermissionChangeKind.Protect or
                MirrorPulseNamespacePermissionChangeKind.RotateRole))
            throw new ArgumentException("The permission change intent is invalid.");
        if (intent.Relocation is { } relocation && (relocation.MemberId == Guid.Empty || relocation.CompletedMoveOperationId == Guid.Empty ||
            intent.RootId is null))
            throw new ArgumentException("Relocated permission changes require a registered member and completed move.");
        if ((intent.Kind == MirrorPulseNamespacePermissionChangeKind.ReplacementProjection) != (intent.ReplacementProjection is not null))
            throw new ArgumentException("Replacement projection requires an explicit retained scope reference.");
        if (intent.ReplacementProjection is { } projection && (projection.OperationId == Guid.Empty || projection.ActionId == Guid.Empty ||
            projection.RestorationId == Guid.Empty || projection.OperationId == intent.OperationId || projection.ActionId == intent.OperationId ||
            projection.RestorationId == intent.OperationId)) throw new ArgumentException("The replacement scope reference is invalid.");
    }

    private static void ValidatePermissionBinding(MirrorPulseLocalFileBinding binding)
    {
        if (binding is null || binding.VolumeSerialNumber == 0 || binding.SyncRootFileId == Guid.Empty || binding.LocalFileId == Guid.Empty)
            throw new ArgumentException("The original namespace object binding is invalid.");
    }

    private static void ValidatePermissionLocation(RootId? rootId, string path, MirrorPulseLocalFileBinding binding)
    {
        ValidatePermissionRelativePath(path);
        if (path is null || path.Length > 32_767 || rootId?.Value == Guid.Empty ||
            (path.Length == 0) != (binding.LocalFileId == binding.SyncRootFileId) || (path.Length == 0) != (rootId is null))
            throw new ArgumentException("The permission evidence's root and relative location are inconsistent.");
    }

    private static void ValidatePermissionRelativePath(string path)
    {
        if (path is null || path.Length > 32_767)
            throw new ArgumentException("The namespace permission location must be bounded.");
        if (path.Length == 0) return;
        if (path.Contains('\\') || path.Split('/').Any(segment => segment.Length is 0 or > 255 || segment is "." or ".." ||
            segment.EndsWith(' ') || segment.EndsWith('.') || segment.Any(character => char.IsControl(character) || character is ':' or '<' or '>' or '"' or '|' or '?' or '*')))
            throw new ArgumentException("The permission evidence requires an exact relative namespace path.");
    }

    private static void ValidatePermissionSid(string sid, bool role)
    {
        if (string.IsNullOrEmpty(sid) || sid.Length > 184 || new SecurityIdentifier(sid).Value != sid ||
            role && (!sid.StartsWith("S-1-5-5-", StringComparison.Ordinal) || sid.Split('-').Length != 6))
            throw new ArgumentException("The namespace permission SID is invalid.");
    }

    private static void ValidatePermissionDacl(string dacl)
    {
        if (string.IsNullOrEmpty(dacl) || dacl.Length > 65_536)
            throw new ArgumentException("The namespace access descriptor is not bounded.");
        var descriptor = new RawSecurityDescriptor(dacl);
        if (descriptor.Owner is not null || descriptor.Group is not null || descriptor.SystemAcl is not null ||
            descriptor.DiscretionaryAcl is null || descriptor.BinaryLength > 65_536 || descriptor.GetSddlForm(AccessControlSections.Access) != dacl)
            throw new ArgumentException("Permission evidence requires a canonical DACL without owner, group or audit sections.");
    }
}
