namespace MirrorPulse.Core.Host;

/// <summary>Host-only process results for clients that cannot yet open the control channel.</summary>
public enum CatalogRecoveryKind
{
    CatalogVersionUnsupported = 41,
    CatalogStorageFull = 42,
    CatalogInUse = 43,
    CatalogCorrupt = 44,
    CatalogRecoveryRequired = 45,
}

public static class CatalogRecoveryGuidance
{
    public static string For(CatalogRecoveryKind kind) => kind switch
    {
        CatalogRecoveryKind.CatalogVersionUnsupported => "Keep the existing data and open it with a compatible version of the app.",
        CatalogRecoveryKind.CatalogStorageFull => "Free space outside the app data directory, then restart the app.",
        CatalogRecoveryKind.CatalogInUse => "Wait for the other owner to exit before restarting the app.",
        CatalogRecoveryKind.CatalogCorrupt => "Keep the database, journal and backups together. Contact support before restoring.",
        CatalogRecoveryKind.CatalogRecoveryRequired => "Keep the database and backups. Contact support before changing the stored schema.",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
