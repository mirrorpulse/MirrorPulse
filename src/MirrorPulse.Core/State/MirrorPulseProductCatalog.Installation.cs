using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MirrorPulse.Adapter.Sdk;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Packaging;

namespace MirrorPulse.Core.State;

public sealed partial class MirrorPulseProductCatalog
{
    public async Task<InstalledAdapter> RemoveInstallationAsync(
        InstallId installId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            await using SqliteCommand query = _connection.CreateCommand();
            query.CommandText = "SELECT payload FROM adapter_topology WHERE id = 1;";
            string? payload = (string?)await query.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            MirrorPulseAdapterTopology current = payload is null ? new([], [], []) : DeserializeTopology(payload);
            InstalledAdapter installation = current.Installations.SingleOrDefault(item => item.InstallId == installId)
                ?? throw new FileNotFoundException("The selected Adapter installation is not registered.");
            EnsureEditionCanRemoveInstallation(current, installId);
            if (current.Instances.Any(instance => instance.InstallId == installId))
                throw new InvalidOperationException("The Adapter installation is still referenced by an instance.");

            var next = new MirrorPulseAdapterTopology(
                current.Installations.Where(item => item.InstallId != installId).ToArray(),
                current.Instances, current.Roots);
            ValidateTopology(next);
            await ValidateManagedRootNamesAsync(next, cancellationToken).ConfigureAwait(false);
            using var transaction = _connection.BeginTransaction();
            await using SqliteCommand update = _connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = "UPDATE adapter_topology SET payload = $payload WHERE id = 1 AND payload = $previous;";
            update.Parameters.AddWithValue("$previous", payload!);
            update.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(next, TopologyJsonOptions));
            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("The installation inventory changed during removal.");
            update.Parameters.Clear();
            update.CommandText = "INSERT INTO pending_installation_cleanup(install_id, payload) VALUES ($id, $installation);";
            update.Parameters.AddWithValue("$id", installId.ToString());
            update.Parameters.AddWithValue("$installation", JsonSerializer.Serialize(installation, TopologyJsonOptions));
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            transaction.Commit();
            return installation;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Verifies a package against the official key or its edition-scoped publisher grant.</summary>
    public Task<InstalledAdapter> InstallSignedAdapterAsync(string packagePath, string signaturePath,
        string installationRoot, string runtimeIdentifier, CancellationToken cancellationToken = default) =>
        InstallSignedAdapterAsync(packagePath, signaturePath, installationRoot, runtimeIdentifier,
            (Guid?)null, null, cancellationToken);

    public Task<InstalledAdapter> InstallSignedAdapterAsync(
        string packagePath, string signaturePath, string installationRoot, string runtimeIdentifier,
        Guid? operationId, Action? beginCommit, CancellationToken cancellationToken, string? expectedDigest = null) =>
        InstallForEditionAsync(packagePath, signaturePath, installationRoot, runtimeIdentifier, null,
            operationId, beginCommit, expectedDigest, cancellationToken);

    /// <summary>Verifies a signed package, then atomically records its installed payload in the Host catalog.</summary>
    public Task<InstalledAdapter> InstallSignedAdapterAsync(
        string packagePath,
        string signaturePath,
        string installationRoot,
        string runtimeIdentifier,
        RSA trustedKey,
        string trustedSigner,
        CancellationToken cancellationToken = default) => InstallSignedAdapterAsync(packagePath, signaturePath,
            installationRoot, runtimeIdentifier, trustedKey, trustedSigner, update: null, cancellationToken);

    internal sealed record AdapterUpdateBinding(InstanceId InstanceId, InstallId CurrentInstallId,
        AdapterPackageIdentity Identity, AdapterInstallSource Source, string SourceReference, string? PublisherKey = null);

    internal Task<InstalledAdapter> InstallSignedAdapterUpdateAsync(
        string packagePath, string installationRoot, string runtimeIdentifier, AdapterUpdateBinding update,
        CancellationToken cancellationToken) =>
        InstallForEditionAsync(packagePath, packagePath + ".signature.json", installationRoot, runtimeIdentifier,
            update, null, null, null, cancellationToken);

    internal async Task<InstalledAdapter> InstallSignedAdapterAsync(
        string packagePath, string signaturePath, string installationRoot, string runtimeIdentifier,
        RSA trustedKey, string trustedSigner, AdapterUpdateBinding? update, CancellationToken cancellationToken,
        Guid? operationId = null, Action? beginCommit = null)
    {
        using var publication = new AdapterPublication(installationRoot);
        SignedProcessAdapterInstallation installation = await SignedProcessAdapterInstaller.InstallAsync(
            packagePath, signaturePath, installationRoot, runtimeIdentifier, trustedKey,
            trustedSigner, update?.Identity, cancellationToken, publication.Begin).ConfigureAwait(false);
        return await RecordInstallationAsync(installation, packagePath, update, operationId, beginCommit,
            null, cancellationToken).ConfigureAwait(false);
    }

    private async Task<InstalledAdapter> RecordInstallationAsync(SignedProcessAdapterInstallation installation,
        string packagePath, AdapterUpdateBinding? update, Guid? operationId, Action? beginCommit,
        AdapterPublisher? publisher, CancellationToken cancellationToken)
    {
        try
        {
            var adapter = new InstalledAdapter(installation.Manifest, operationId is { } id ? new InstallId(id) : InstallId.New(),
                installation.InstallationDirectory, installation.PackageSha256,
                update?.Source ?? AdapterInstallSource.LocalFile, update?.SourceReference ?? Path.GetFullPath(packagePath), true,
                DateTimeOffset.UtcNow, AdapterLifecycleState.Installed)
            {
                SignedInventory = installation.SignedInventory,
                PublisherKeySha256 = publisher?.KeySha256,
                PublisherSigner = publisher?.Signer,
            };
            beginCommit?.Invoke();
            await AddInstallationAsync(adapter, update, cancellationToken, operationId: operationId).ConfigureAwait(false);
            return adapter;
        }
        catch
        {
            Directory.Delete(installation.InstallationDirectory, recursive: true);
            throw;
        }
    }

    /// <summary>Appends one installed package without replacing existing instances or first-level roots.</summary>
    public Task AddInstallationAsync(
        InstalledAdapter installation,
        CancellationToken cancellationToken = default) => AddInstallationAsync(installation, updateBinding: null, cancellationToken);

    private async Task<bool> AddInstallationAsync(InstalledAdapter installation, AdapterUpdateBinding? updateBinding,
        CancellationToken cancellationToken, bool recordEditionReceipt = false, Guid? operationId = null)
    {
        ArgumentNullException.ThrowIfNull(installation);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            PublisherTrust.WhileTrusted(installation, static () => true);
            using SqliteTransaction? receipt = recordEditionReceipt || operationId.HasValue
                ? _connection.BeginTransaction()
                : null;
            await using SqliteCommand query = _connection.CreateCommand();
            query.Transaction = receipt;
            query.CommandText = "SELECT payload FROM adapter_topology WHERE id = 1;";
            string? payload = (string?)await query.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            MirrorPulseAdapterTopology current = payload is null ? new([], [], []) : DeserializeTopology(payload);
            InstalledAdapter[] existing = current.Installations
                .Where(item => item.AdapterId == installation.AdapterId).ToArray();
            if (recordEditionReceipt)
            {
                await using SqliteCommand applied = _connection.CreateCommand();
                applied.Transaction = receipt;
                applied.CommandText = """
                    INSERT INTO edition_adapter_receipts (package_sha256) VALUES ($digest)
                    ON CONFLICT(package_sha256) DO NOTHING;
                    """;
                applied.Parameters.AddWithValue("$digest", installation.PackageSha256.Hexadecimal);
                if (await applied.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 0)
                    return false;
                if (existing.Any(item => item.IsSigned && item.PackageSha256 == installation.PackageSha256))
                {
                    receipt!.Commit();
                    return false;
                }
                if (existing.Any(item => item.Version == installation.Version))
                    throw new InvalidDataException("The bundled Adapter version is already installed with different package bytes.");
            }

            if (!recordEditionReceipt && installation.SignedInventory is not null &&
                existing.Any(item => AdapterPackageVersion.Parse(item.Version) >= AdapterPackageVersion.Parse(installation.Version)))
                throw new InvalidDataException("Select a retained installation to roll back. New packages must have a higher version.");

            if (updateBinding is not null && (!current.Instances.Any(instance => instance.InstanceId == updateBinding.InstanceId &&
                    instance.InstallId == updateBinding.CurrentInstallId && instance.Enabled) ||
                existing.Any(item => item.Version == installation.Version)))
                throw new InvalidDataException("The deployment or installed versions changed. Check for Adapter updates again.");
            if (current.Installations.Any(item => item.InstallId == installation.InstallId ||
                string.Equals(item.InstallationDirectory, installation.InstallationDirectory,
                    StringComparison.OrdinalIgnoreCase)) ||
                !AdapterInstallationLimitValidator.Validate(installation.Manifest, existing.Length).Allowed ||
                existing.Any(item => !AdapterInstallationLimitValidator.Validate(
                    item.Manifest, existing.Length).Allowed))
            {
                throw new InvalidDataException("The Adapter installation ID, directory, or installation limit conflicts.");
            }

            var next = new MirrorPulseAdapterTopology(
                [.. current.Installations, installation], current.Instances, current.Roots);
            ValidateTopology(next);
            ValidateEditionTopology(next);
            await ValidateManagedRootNamesAsync(next, cancellationToken, receipt).ConfigureAwait(false);
            await using SqliteCommand update = _connection.CreateCommand();
            update.Transaction = receipt;
            update.CommandText = """
                INSERT INTO adapter_topology (id, payload) VALUES (1, $payload)
                ON CONFLICT(id) DO UPDATE SET payload = excluded.payload;
                """;
            update.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(next, TopologyJsonOptions));
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (operationId is { } commandId)
            {
                await using var seal = _connection.CreateCommand();
                seal.Transaction = receipt;
                seal.CommandText = """
                    UPDATE user_commands SET state='completed'
                    WHERE command_id=$id AND state='running' AND action='adapter.install';
                    """;
                seal.Parameters.AddWithValue("$id", commandId.ToString("D"));
                if (await seal.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidDataException("The installation no longer owns its operation.");
            }
            receipt?.Commit();
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }
}
