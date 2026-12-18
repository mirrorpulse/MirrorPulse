using Microsoft.Data.Sqlite;
using MirrorPulse.Core.Configuration;

namespace MirrorPulse.Core.State;

/// <summary>Stable startup failure without database paths, SQL or user-controlled schema names.</summary>
public sealed class CatalogRecoveryException : IOException
{
    public string Code { get; }

    internal CatalogRecoveryException(string code, string guidance, Exception cause)
        : base($"{code}. {guidance}", cause) => Code = code;
}

public sealed partial class MirrorPulseProductCatalog
{
    private const string UnsupportedVersion = "The MP product catalog schema is outside the supported version range.";

    /// <summary>Classify failures at the Host boundary before starting any synchronization work.</summary>
    public static async Task<MirrorPulseProductCatalog> OpenForHostAsync(
        MirrorPulseStoragePaths paths, CancellationToken cancellationToken = default)
    {
        try
        {
            return await OpenAsync(paths, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException failure) when (failure.Message == UnsupportedVersion)
        {
            throw new CatalogRecoveryException("CatalogVersionUnsupported",
                "Keep the existing data and open it with a compatible version of the app.", failure);
        }
        catch (Exception failure) when (failure is SqliteException { SqliteErrorCode: 13 } ||
            failure is IOException { HResult: unchecked((int)0x80070070) or unchecked((int)0x80070027) })
        {
            throw new CatalogRecoveryException("CatalogStorageFull",
                "Free space outside the app data directory, then restart the app.", failure);
        }
        catch (Exception failure) when (failure is SqliteException { SqliteErrorCode: 5 or 6 } ||
            failure is IOException { HResult: unchecked((int)0x80070020) or unchecked((int)0x80070021) })
        {
            throw new CatalogRecoveryException("CatalogInUse",
                "Wait for the other owner to exit before restarting the app.", failure);
        }
        catch (SqliteException failure) when (failure.SqliteErrorCode is 11 or 26)
        {
            throw new CatalogRecoveryException("CatalogCorrupt",
                "Keep the database, journal and backups together. Contact support before restoring.", failure);
        }
        catch (Exception failure) when (failure is InvalidDataException or SqliteException { SqliteErrorCode: 1 or 17 or 19 })
        {
            throw new CatalogRecoveryException("CatalogRecoveryRequired",
                "Keep the database and backups. Contact support before changing the stored schema.", failure);
        }
    }
}
