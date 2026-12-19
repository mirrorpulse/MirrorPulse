using Microsoft.Data.Sqlite;
using MirrorPulse.Core.Configuration;

namespace MirrorPulse.Core.State;

/// <summary>Host-only process results for clients that cannot yet open the control channel.</summary>
public enum CatalogRecoveryKind
{
    CatalogVersionUnsupported = 41,
    CatalogStorageFull = 42,
    CatalogInUse = 43,
    CatalogCorrupt = 44,
    CatalogRecoveryRequired = 45,
}

/// <summary>Stable startup failure without database paths, SQL or user-controlled schema names.</summary>
public sealed class CatalogRecoveryException : IOException
{
    public CatalogRecoveryKind Kind { get; }
    public string Code => Kind.ToString();

    internal CatalogRecoveryException(CatalogRecoveryKind kind, Exception cause)
        : base($"{kind}. {Guidance(kind)}", cause) => Kind = kind;

    public static string Guidance(CatalogRecoveryKind kind) => kind switch
    {
        CatalogRecoveryKind.CatalogVersionUnsupported => "Keep the existing data and open it with a compatible version of the app.",
        CatalogRecoveryKind.CatalogStorageFull => "Free space outside the app data directory, then restart the app.",
        CatalogRecoveryKind.CatalogInUse => "Wait for the other owner to exit before restarting the app.",
        CatalogRecoveryKind.CatalogCorrupt => "Keep the database, journal and backups together. Contact support before restoring.",
        CatalogRecoveryKind.CatalogRecoveryRequired => "Keep the database and backups. Contact support before changing the stored schema.",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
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
            throw new CatalogRecoveryException(CatalogRecoveryKind.CatalogVersionUnsupported, failure);
        }
        catch (Exception failure) when (failure is SqliteException { SqliteErrorCode: 13 } ||
            failure is IOException { HResult: unchecked((int)0x80070070) or unchecked((int)0x80070027) })
        {
            throw new CatalogRecoveryException(CatalogRecoveryKind.CatalogStorageFull, failure);
        }
        catch (Exception failure) when (failure is SqliteException { SqliteErrorCode: 5 or 6 } ||
            failure is IOException { HResult: unchecked((int)0x80070020) or unchecked((int)0x80070021) })
        {
            throw new CatalogRecoveryException(CatalogRecoveryKind.CatalogInUse, failure);
        }
        catch (SqliteException failure) when (failure.SqliteErrorCode is 11 or 26)
        {
            throw new CatalogRecoveryException(CatalogRecoveryKind.CatalogCorrupt, failure);
        }
        catch (Exception failure) when (failure is InvalidDataException or SqliteException { SqliteErrorCode: 1 or 17 or 19 })
        {
            throw new CatalogRecoveryException(CatalogRecoveryKind.CatalogRecoveryRequired, failure);
        }
    }
}
