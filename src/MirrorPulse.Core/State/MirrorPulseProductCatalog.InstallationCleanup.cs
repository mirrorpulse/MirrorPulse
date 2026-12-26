using System.Text.Json;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Packaging;

namespace MirrorPulse.Core.State;

public sealed partial class MirrorPulseProductCatalog
{
    /// <summary>Recover interrupted publications at startup and resume committed removals.</summary>
    public async Task<int> RecoverInstallationCleanupAsync(string installationRoot,
        InstallId? selected = null, CancellationToken cancellationToken = default)
    {
        var paths = new CurrentUserAdapterPathProvider(installationRoot);
        var service = new AdapterUninstallService(paths, new AdapterActivationPointerStore(paths));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await using var command = _connection.CreateCommand();
            command.CommandText = "SELECT payload FROM adapter_topology WHERE id = 1;";
            var raw = (string?)await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            var current = raw is null ? new MirrorPulseAdapterTopology([], [], []) : DeserializeTopology(raw);
            int pending = selected is null
                ? AdapterPublication.Recover(installationRoot, current.Installations, cancellationToken) : 0;
            string cursor = "";
            while (true)
            {
                command.Parameters.Clear();
                command.CommandText = """
                    SELECT install_id, payload FROM pending_installation_cleanup
                    WHERE install_id > $cursor AND ($selected IS NULL OR install_id = $selected)
                    ORDER BY install_id LIMIT 1;
                    """;
                command.Parameters.AddWithValue("$cursor", cursor);
                command.Parameters.AddWithValue("$selected", (object?)selected?.ToString() ?? DBNull.Value);
                InstalledAdapter installation;
                await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) return pending;
                    cursor = reader.GetString(0);
                    installation = JsonSerializer.Deserialize<InstalledAdapter>(reader.GetString(1), TopologyJsonOptions)
                        ?? throw new InvalidDataException("Missing installation cleanup record.");
                }

                if (installation.InstallId.ToString() != cursor ||
                    current.Installations.Any(item => item.InstallId == installation.InstallId ||
                        string.Equals(item.InstallationDirectory, installation.InstallationDirectory, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Installation cleanup conflicts with the live inventory.");

                try
                {
                    service.RemoveCommittedPayload(installation, cancellationToken);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    pending++;
                    continue;
                }

                command.Parameters.Clear();
                command.CommandText = "DELETE FROM pending_installation_cleanup WHERE install_id = $id;";
                command.Parameters.AddWithValue("$id", cursor);
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally { _gate.Release(); }
    }
}
