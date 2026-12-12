using System.Text.Json;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;

namespace MirrorPulse.Core.State;

public sealed partial class MirrorPulseProductCatalog
{
    // The old configuration and vault references remain authoritative until
    // the candidate connects. No catalog lock is held during the handshake.
    internal sealed class DeploymentChange(InstanceId id)
    {
        internal InstanceId Id => id;
        internal string Original { get; private set; } = null!;
        internal MirrorPulseAdapterTopology Candidate { get; private set; } = null!;

        internal void Prepare(string original, MirrorPulseAdapterTopology candidate)
        {
            Original = original;
            Candidate = candidate;
        }
    }

    internal async Task CommitDeploymentChangeAsync(DeploymentChange change, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            ValidateTopology(change.Candidate);
            ValidateEditionTopology(change.Candidate);
            await ValidateManagedRootNamesAsync(change.Candidate, token).ConfigureAwait(false);
            await using var update = _connection.CreateCommand();
            update.CommandText = "UPDATE adapter_topology SET payload = $next WHERE id = 1 AND payload = $original;";
            update.Parameters.AddWithValue("$next", JsonSerializer.Serialize(change.Candidate, TopologyJsonOptions));
            update.Parameters.AddWithValue("$original", change.Original);
            if (await update.ExecuteNonQueryAsync(token).ConfigureAwait(false) != 1)
                throw new AdapterConfigurationRevisionException();
        }
        finally { _gate.Release(); }
    }
}
