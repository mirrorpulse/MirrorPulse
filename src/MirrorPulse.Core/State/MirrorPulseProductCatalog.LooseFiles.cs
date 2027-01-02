using System.Globalization;

namespace MirrorPulse.Core.State;

public sealed partial class MirrorPulseProductCatalog
{
    // Convert only the exact startup review into a local disposition. The
    // original feed ID remains durable across a crash before acknowledgement.
    internal async Task<bool> RecordLooseFileRemovalAsync(MirrorPulseBlockedLocalOperation review,
        Guid operationId, string relativePath, DateTimeOffset observedAt, CancellationToken token)
    {
        if (review.Reason != MirrorPulseLocalOperationBlockReason.NamespaceIdentityReviewRequired ||
            review.InstanceId is null || operationId == Guid.Empty || operationId == review.OperationId ||
            !review.RelativePath.Contains('/') ||
            review.RelativePath[(review.RelativePath.IndexOf('/') + 1)..] != relativePath.Replace('\\', '/'))
            return false;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            using var tx = _connection.BeginTransaction();
            await using var sql = _connection.CreateCommand();
            sql.Transaction = tx;
            sql.Parameters.AddWithValue("$instance", review.InstanceId.ToString());
            sql.Parameters.AddWithValue("$path", review.RelativePath);
            sql.Parameters.AddWithValue("$relative", relativePath);
            sql.Parameters.AddWithValue("$review", review.OperationId.ToString("D"));
            sql.Parameters.AddWithValue("$id", operationId.ToString("D"));
            sql.Parameters.AddWithValue("$when", observedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            sql.Parameters.AddWithValue("$identity", (int)review.Reason);
            sql.Parameters.AddWithValue("$held", (int)MirrorPulseLocalOperationBlockReason.LocalDeletionReviewRequired);
            sql.Parameters.AddWithValue("$removed", (int)MirrorPulseLocalOperationBlockReason.UnregisteredFileRemoved);
            sql.CommandText = """
                SELECT 1 FROM blocked_local_operations WHERE operation_id=$id AND instance_id=$instance
                    AND relative_path=$path AND reason=$removed AND observed_utc=$when;
                """;
            if (await sql.ExecuteScalarAsync(token).ConfigureAwait(false) is not null) return true;
            sql.CommandText = """
                DELETE FROM blocked_local_operations WHERE operation_id=$review AND instance_id=$instance
                    AND relative_path=$path AND reason=$identity AND observed_utc <= $when;
                """;
            if (await sql.ExecuteNonQueryAsync(token).ConfigureAwait(false) != 1) return false;
            sql.CommandText = """
                INSERT INTO blocked_local_operations(operation_id,instance_id,relative_path,reason,observed_utc)
                VALUES($id,$instance,$path,$removed,$when)
                ON CONFLICT(operation_id) DO UPDATE SET reason=$removed,relative_path=$path
                WHERE reason=$held AND relative_path=$relative AND instance_id=$instance AND observed_utc=$when;
                """;
            if (await sql.ExecuteNonQueryAsync(token).ConfigureAwait(false) != 1) return false;
            tx.Commit();
            return true;
        }
        finally { _gate.Release(); }
    }
}
