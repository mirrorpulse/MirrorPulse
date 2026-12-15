using MirrorPulse.Core.Contracts;

namespace MirrorPulse.Core.Packaging;

public sealed record AdapterUninstallResult(InstallId InstallId, bool InstallationRemoved, bool ActivePointerCleared);

/// <summary>
/// Removes one installed Adapter copy while preserving other versions and installations.
/// </summary>
public sealed class AdapterUninstallService
{
    private readonly CurrentUserAdapterPathProvider _paths;
    private readonly AdapterActivationPointerStore _activation;

    public AdapterUninstallService(
        CurrentUserAdapterPathProvider paths,
        AdapterActivationPointerStore activation)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(activation);
        _paths = paths;
        _activation = activation;
    }

    // The signed installer promotes a random staging directory to a direct
    // child of the edition installation root. It never uses an active pointer.
    internal void RemoveCommittedPayload(InstalledAdapter installation, CancellationToken token)
    {
        string path = Path.GetFullPath(installation.InstallationDirectory);
        string leaf = Path.GetFileName(path);
        if (!installation.IsSigned || !Guid.TryParseExact(leaf, "N", out var id) || id == Guid.Empty ||
            !string.Equals(path, Path.Combine(_paths.RootDirectory, id.ToString("N")), StringComparison.OrdinalIgnoreCase))
            throw new IOException("The cleanup record is outside the signed installation layout.");

        token.ThrowIfCancellationRequested();
        try
        {
            if (((File.GetAttributes(_paths.RootDirectory) | File.GetAttributes(path)) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Cannot clean an installation through a redirected directory.");
            Directory.Delete(path, recursive: true);
        }
        catch (FileNotFoundException) when (!Directory.Exists(path)) { }
        catch (DirectoryNotFoundException) when (!Directory.Exists(path)) { }
    }

    public async Task<AdapterUninstallResult> UninstallAsync(
        InstalledAdapter installedAdapter,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(installedAdapter);
        var expected = Path.GetFullPath(_paths.GetInstallationDirectory(
            installedAdapter.AdapterId,
            installedAdapter.Version,
            installedAdapter.InstallId));
        var actual = Path.GetFullPath(installedAdapter.InstallationDirectory);
        if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The installed Adapter path is outside the managed installation layout.", nameof(installedAdapter));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var removed = Directory.Exists(actual);
        if (removed)
        {
            Directory.Delete(actual, recursive: true);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var active = await _activation.ReadAsync(installedAdapter.AdapterId, cancellationToken).ConfigureAwait(false);
        var pointerCleared = active?.InstallId == installedAdapter.InstallId;
        if (pointerCleared)
        {
            var pointerPath = _activation.GetPointerPath(installedAdapter.AdapterId);
            if (File.Exists(pointerPath))
            {
                File.Delete(pointerPath);
            }
        }

        return new AdapterUninstallResult(installedAdapter.InstallId, removed, pointerCleared);
    }
}
