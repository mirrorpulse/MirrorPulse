using MirrorPulse.Core.Contracts;

namespace MirrorPulse.Core.State;

public sealed partial class MirrorPulseProductCatalog
{
    /// <summary>Finds the unique original deletion owner without creating a replacement command.</summary>
    public async Task<MirrorPulseRemoteDeleteResolution?> ReadRemoteDeleteResolutionForConflictAsync(Guid conflictId, CancellationToken token = default)
    {
        if (conflictId == Guid.Empty) throw new ArgumentException("The original SDK conflict identity is required.", nameof(conflictId));
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed(); using var transaction = _connection.BeginTransaction(deferred: true);
            await using var query = _connection.CreateCommand(); query.Transaction = transaction;
            query.CommandText = "SELECT command_id FROM remote_delete_resolutions WHERE conflict_id=$conflict;";
            query.Parameters.AddWithValue("$conflict", conflictId.ToString("D"));
            var id = await query.ExecuteScalarAsync(token).ConfigureAwait(false);
            var result = id is string value ? await RequireRemoteDeleteResolutionAsync(Guid.Parse(value), transaction, token).ConfigureAwait(false) : null;
            transaction.Commit(); return result;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Matches an official tombstone to its original, settled KeepRemote decision.</summary>
    internal async Task<bool> HasCompletedRemoteDeleteAsync(RootRegistration root, Guid itemId, string remoteId,
        string relativePath, bool isDirectory, string? revision, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed(); using var transaction = _connection.BeginTransaction(deferred: true);
            var owners = await ReadControlledRetirementGenerationsCoreAsync(itemId, transaction, token).ConfigureAwait(false);
            if (owners.Count != 1) return false;
            var member = owners[0];
            if (member.Phase != MirrorPulseNamespaceRetirementPhase.Completed || member.ExplicitSourceNameEpoch is null ||
                member.Intent.BatchOperationId is not { } commandId ||
                member.Intent.RootId != root.RootId || member.Intent.RelativePath != relativePath || member.Intent.IsDirectory != isDirectory)
                return false;
            var decision = await RequireRemoteDeleteResolutionAsync(commandId, transaction, token).ConfigureAwait(false);
            if (decision.CompletedAt is not { } completedAt || decision.Plan is not { Version: 2 } plan ||
                plan.RootKey != root.UniquenessKey || plan.Decision.Conflict.InstanceId != root.InstanceId)
                return false;
            var entry = plan.Entries.Single(value => value.Original.Context.Member.MemberId == member.Intent.MemberId);
            if (entry.Original.Identity.ItemId != itemId || entry.Original.Identity.RemoteId != remoteId ||
                revision != (entry.Ordinal == 0 ? plan.Decision.Conflict.RemoteRevision : entry.OfficialRemoteRevision))
                return false;
            var command = await ReadRemoteConflictActionCoreAsync(commandId, transaction, token).ConfigureAwait(false);
            bool match = command?.Receipt is { } receipt && receipt.Intent == plan.Decision && receipt.ObservedAt >= completedAt &&
                receipt.Status is MirrorPulseRemoteConflictObservedStatus.Applied or MirrorPulseRemoteConflictObservedStatus.AlreadyApplied;
            transaction.Commit();
            return match;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Finds a bounded page of owned decisions still requiring settlement or a terminal command receipt.</summary>
    public async Task<IReadOnlyList<MirrorPulseRemoteDeleteResolution>> ReadPendingRemoteDeleteResolutionsAsync(
        RootId rootId, Guid? afterCommandId = null, int limit = 64, CancellationToken token = default)
    {
        if (rootId.Value == Guid.Empty || afterCommandId == Guid.Empty || limit is < 1 or > 64)
            throw new ArgumentException("Explicit Delete recovery requires a stable root and a page of one to64 commands.");
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed(); using var transaction = _connection.BeginTransaction(deferred: true);
            var ids = new List<Guid>();
            await using (var query = _connection.CreateCommand())
            {
                query.Transaction = transaction;
                query.CommandText = """
                    SELECT r.command_id FROM remote_delete_resolutions r
                    LEFT JOIN remote_conflict_actions a ON a.command_id=r.command_id
                    WHERE r.root_id=$root AND ($after IS NULL OR r.command_id>$after)
                      AND (r.completed=0 OR a.outcome_payload IS NULL)
                    ORDER BY r.command_id LIMIT $limit;
                    """;
                query.Parameters.AddWithValue("$root", rootId.ToString());
                query.Parameters.AddWithValue("$after", afterCommandId is { } after ? after.ToString("D") : DBNull.Value);
                query.Parameters.AddWithValue("$limit", limit);
                await using var reader = await query.ExecuteReaderAsync(token).ConfigureAwait(false);
                while (await reader.ReadAsync(token).ConfigureAwait(false)) ids.Add(Guid.Parse(reader.GetString(0)));
            }
            var result = new List<MirrorPulseRemoteDeleteResolution>(ids.Count);
            foreach (var id in ids)
                result.Add(await RequireRemoteDeleteResolutionAsync(id, transaction, token).ConfigureAwait(false));
            transaction.Commit(); return result.AsReadOnly();
        }
        finally { _gate.Release(); }
    }
}
