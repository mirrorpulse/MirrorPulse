using System.Text.Json;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;

namespace MirrorPulse.Core.State;

public sealed partial class MirrorPulseProductCatalog
{
    // No filesystem or remote deletes. The disabled label stays reserved so a
    // later deployment can never inherit a former deployment's files or queue.
    public async Task PreviewDeploymentRemovalAsync(InstanceId id, InstallId expectedInstall,
        Guid expectedRevision, CancellationToken token) =>
        _ = await CheckDeploymentRemovalAsync(id, expectedInstall, expectedRevision, false, token).ConfigureAwait(false);

    internal Task<MirrorPulseAdapterTopology> RemoveDisabledDeploymentAsync(
        InstanceId id, InstallId expectedInstall, Guid expectedRevision, CancellationToken token) =>
        CheckDeploymentRemovalAsync(id, expectedInstall, expectedRevision, true, token);

    private async Task<MirrorPulseAdapterTopology> CheckDeploymentRemovalAsync(
        InstanceId id, InstallId expectedInstall, Guid expectedRevision, bool commit, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            if (_edition.DirectAdapterId is not null)
                throw new DeploymentRemovalException(DeploymentRemovalBlock.DedicatedEdition);
            using var transaction = _connection.BeginTransaction();
            await using var command = _connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT payload FROM adapter_topology WHERE id=1;";
            var current = DeserializeTopology((string?)await command.ExecuteScalarAsync(token).ConfigureAwait(false)
                ?? throw new FileNotFoundException("The deployment does not exist."));
            var instance = current.Instances.SingleOrDefault(item => item.InstanceId == id)
                ?? throw new FileNotFoundException("The deployment does not exist.");
            if (instance.InstallId != expectedInstall || (instance.ConfigurationRevision ?? Guid.Empty) != expectedRevision)
                throw new AdapterConfigurationRevisionException();
            var roots = current.Roots.Where(item => item.InstanceId == id).ToArray();
            if (instance.Enabled || roots.Length != 1 || roots[0].IsRetired || roots[0].State != RootRegistrationState.Disabled)
                throw new DeploymentRemovalException(DeploymentRemovalBlock.NotPaused);

            var fences = await ReadNamespaceRootFencesCoreAsync(true, transaction, token).ConfigureAwait(false);
            var renames = await ReadManagedRootRenamesCoreAsync(token, transaction).ConfigureAwait(false);
            command.Parameters.AddWithValue("$id", id.ToString());
            command.CommandText = """
                SELECT EXISTS(SELECT 1 FROM pending_remote_batches WHERE instance_id=$id)
                    OR EXISTS(SELECT 1 FROM retained_remote_batches WHERE instance_id=$id)
                    OR EXISTS(SELECT 1 FROM root_pending_remote_batches WHERE instance_id=$id)
                """;
            if ((long)(await command.ExecuteScalarAsync(token).ConfigureAwait(false))! != 0)
                throw new DeploymentRemovalException(DeploymentRemovalBlock.RemoteBatch);
            command.CommandText = $"""
                SELECT EXISTS(SELECT 1 FROM upload_conflicts WHERE instance_id=$id AND status=0)
                    OR EXISTS(SELECT 1 FROM remote_conflict_projections WHERE {PendingRemoteConflict} instance_id=$id);
                """;
            if (roots.Any(root => fences.Contains(root.RootId) || renames.Any(r => r.RootId == root.RootId && r.IsPending)))
                throw new DeploymentRemovalException(DeploymentRemovalBlock.Recovery);
            if ((long)(await command.ExecuteScalarAsync(token).ConfigureAwait(false))! != 0)
                throw new DeploymentRemovalException(DeploymentRemovalBlock.Conflict);

            command.CommandText = "SELECT EXISTS(SELECT 1 FROM blocked_local_operations WHERE instance_id=$id OR instance_id IS NULL);";
            if ((long)(await command.ExecuteScalarAsync(token).ConfigureAwait(false))! != 0 ||
                await AnyIncompleteMutationCoreAsync(row => row.Intent.InstanceId == id, transaction, token).ConfigureAwait(false))
                throw new DeploymentRemovalException(DeploymentRemovalBlock.LocalChanges);

            if (!commit) return current;
            var next = current with
            {
                Instances = current.Instances.Where(item => item.InstanceId != id).ToArray(),
                Roots = current.Roots.Select(root => root.InstanceId == id ? root with { IsRetired = true } : root).ToArray()
            };
            ValidateTopology(next);
            command.CommandText = """
                UPDATE adapter_topology SET payload=$payload WHERE id=1;
                DELETE FROM worker_quarantine WHERE instance_id=$id;
                DELETE FROM instance_runtime WHERE instance_id=$id;
                """;
            command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(next, TopologyJsonOptions));
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            transaction.Commit();
            return next;
        }
        finally { _gate.Release(); }
    }
}
