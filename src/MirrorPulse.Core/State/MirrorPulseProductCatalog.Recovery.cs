using Microsoft.Data.Sqlite;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Host;

namespace MirrorPulse.Core.State;

/// <summary>Stable startup failure without database paths, SQL or user-controlled schema names.</summary>
public sealed class CatalogRecoveryException : IOException
{
    public CatalogRecoveryKind Kind { get; }
    public string Code => Kind.ToString();

    internal CatalogRecoveryException(CatalogRecoveryKind kind, Exception cause)
        : base($"{kind}. {CatalogRecoveryGuidance.For(kind)}", cause) => Kind = kind;
}

public sealed partial class MirrorPulseProductCatalog
{
    private const string UnsupportedVersion = "The MP product catalog schema is outside the supported version range.";

    /// <summary>Classify failures at the Host boundary before starting any synchronization work.</summary>
    public static Task<MirrorPulseProductCatalog> OpenForHostAsync(
        MirrorPulseStoragePaths paths, CancellationToken cancellationToken = default) =>
        WithRecoveryGuidanceAsync(() => OpenAsync(paths, cancellationToken));

    /// <summary>Back up an offline catalog without applying DDL or starting any sync service.</summary>
    public static Task<string> BackupForHostAsync(MirrorPulseStoragePaths paths, CancellationToken token = default) =>
        WithRecoveryGuidanceAsync(async () =>
        {
            token.ThrowIfCancellationRequested();
            string path = paths.ProductCatalogDatabasePath;
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
                throw new InvalidDataException("No stored catalog is available.");
            using var owner = new FileStream(path + ".owner", FileMode.OpenOrCreate, FileAccess.ReadWrite,
                FileShare.None, 1, FileOptions.DeleteOnClose);
            string target = path + ".recovery-" + Guid.NewGuid().ToString("N") + ".backup";
            string pending = target + ".working";
            var options = new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Cache = SqliteCacheMode.Private,
                Pooling = false
            };
            await using var source = new SqliteConnection(options.ToString());
            await source.OpenAsync(token).ConfigureAwait(false);
            long version = await ReadCatalogPragmaAsync(source, "PRAGMA user_version;", token).ConfigureAwait(false);
            bool created = false;
            try
            {
                await using (var copy = await CopyNewDatabaseAsync(source, pending, () => created = true, token).ConfigureAwait(false))
                {
                    await SealSnapshotAsync(copy, version, token).ConfigureAwait(false);
                }
                options.DataSource = pending;
                await using (var readback = new SqliteConnection(options.ToString()))
                {
                    await readback.OpenAsync(token).ConfigureAwait(false);
                    await CheckSnapshotAsync(readback, version, token).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
                File.Move(pending, target);
                return target;
            }
            finally
            {
                if (created && File.Exists(pending)) File.Delete(pending);
            }
        });

    internal static async Task<T> WithRecoveryGuidanceAsync<T>(Func<Task<T>> operation)
    {
        try
        {
            return await operation().ConfigureAwait(false);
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
        catch (Exception failure) when (failure is UnauthorizedAccessException or SqliteException { SqliteErrorCode: 3 or 8 or 14 })
        {
            throw new CatalogRecoveryException(CatalogRecoveryKind.CatalogUnavailable, failure);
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
