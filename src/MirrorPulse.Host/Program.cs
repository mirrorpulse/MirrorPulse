using MirrorPulse.Core;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Diagnostics;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.State;
using MirrorPulse.Host;

if (!MirrorPulsePlatform.IsCurrentSupported())
{
    Console.Error.WriteLine(MirrorPulsePlatform.Requirement);
    return 8;
}

bool selecting = args is ["--select-root", _];
if ((!selecting && args.Length > 1) || (args.Length == 1 && args[0] is not ("--run-once" or "--backup-catalog" or "--verify-removal")))
{
    Console.Error.WriteLine("Usage: MirrorPulse.Host [--run-once | --backup-catalog]");
    return 2;
}

MirrorPulseEdition edition = ProductInfo.Edition;
bool installed = string.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
    Path.Combine(edition.InstallationDirectory, "host"), StringComparison.OrdinalIgnoreCase);
MirrorPulseStoragePaths paths;
try
{
    if (args is ["--verify-removal"])
    {
        if (!installed) return 2;
        DesktopSyncLocation.VerifyRemoval(edition);
        return 0;
    }
    string dataRoot = !installed && Environment.GetEnvironmentVariable(edition.EnvironmentPrefix + "DATA_ROOT") is { Length: > 0 } configuredDataRoot
        ? Path.GetFullPath(configuredDataRoot) : edition.DataDirectory;
    string syncRoot = installed ? DesktopSyncLocation.Resolve(edition, selecting ? args[1] : null)
        : Environment.GetEnvironmentVariable(edition.EnvironmentPrefix + "SYNC_ROOT") is { Length: > 0 } configuredSyncRoot
            ? Path.GetFullPath(configuredSyncRoot)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), edition.IdentityPrefix);
    if (selecting) return installed ? 0 : 2;
    paths = new MirrorPulseStoragePaths(syncRoot, dataRoot);
}
catch (Exception failure) when (failure is not OutOfMemoryException)
{
    try
    {
        using var log = new LocalRollingLogWriter(Path.Combine(edition.DataDirectory, "logs"));
        await log.WriteAsync(new LogEntry(LogLevel.Error, "host", "HostStartupFailed", DateTimeOffset.UtcNow,
            [new("failureCategory", SafeDiagnosticPolicy.ClassifyFailure(failure)),
                new("failureSite", MirrorPulseStartupFailureTrace.ReadSite(failure).ToString()),
                new("failureKind", MirrorPulseStartupFailureTrace.ReadKind(failure)),
                new("hresult", failure.HResult.ToString("X8", System.Globalization.CultureInfo.InvariantCulture))]));
    }
    catch (Exception error) when (error is not OutOfMemoryException) { }
    Console.Error.WriteLine("Cannot verify this edition's sync directory.");
    return installed ? MirrorPulse.Control.Client.MirrorPulseHostStartupCoordinator.SyncLocationUnavailableExitCode : 1;
}

try
{
    if (args is ["--backup-catalog"])
    {
        await MirrorPulseProductCatalog.BackupForHostAsync(paths);
        return 0;
    }
    var application = await MirrorPulseHostApplication.CreateAsync(paths);
    using var shutdown = new CancellationTokenSource();
    ConsoleCancelEventHandler cancel = (_, eventArgs) =>
    {
        eventArgs.Cancel = true;
        shutdown.Cancel();
    };
    Console.CancelKeyPress += cancel;
    Exception? failure = null;
    try
    {
        if (args.Length == 0)
        {
            await application.RunAsync(shutdown.Token);
        }
        else
        {
            await application.StartAsync(shutdown.Token);
            Console.WriteLine($"{ProductInfo.Name} Cloud Files session started at {paths.SyncRootPath}.");
        }
    }
    catch (OperationCanceledException) when (shutdown.IsCancellationRequested || application.ShutdownRequested)
    {
    }
    catch (Exception original) { failure = original; }
    finally
    {
        Console.CancelKeyPress -= cancel;
    }
    await MirrorPulseHostResourceCleanup.RunAsync([application.DisposeAsync], failure);
    return 0;
}
catch (Exception exception)
{
    try
    {
        using var log = new LocalRollingLogWriter(Path.Combine(paths.DataRootPath, "logs"));
        Exception originalStartupFailure = MirrorPulseStartupFailureTrace.ReadOriginalException(exception);
        string code = exception.Message switch
        {
            "The actual Shell root policy does not match content synchronization." => "ShellRootPolicyMismatch",
            "CfSharp registration metadata does not match the MirrorPulse root." => "CloudRootMetadataMismatch",
            "The existing Cloud Files registration belongs to another root identity." => "CloudRootIdentityMismatch",
            "The existing Shell registration belongs to another provider." => "ShellRootOwnershipMismatch",
            "The MirrorPulse Shell registration belongs to another sync root." => "ShellRootPathMismatch",
            "Anchor protection requires the actual single-link current-user sync-root directory." => "NamespaceAnchorBindingMismatch",
            "The sync-root anchor owner does not match the current Host user." => "NamespaceAnchorOwnerMismatch",
            _ when exception.Message.StartsWith("Shell sync-root registration failed with HRESULT", StringComparison.Ordinal) => "ShellRootRegistrationFailed",
            _ when exception is ConfigurationReadException => ConfigurationReadException.Code,
            _ when exception is CatalogRecoveryException recovery => recovery.Code,
            _ => "HostStartupFailed",
        };
        await log.WriteAsync(new LogEntry(LogLevel.Error, "host", code, DateTimeOffset.UtcNow,
            [new("failureCategory", SafeDiagnosticPolicy.ClassifyFailure(originalStartupFailure)),
                new("failureSite", MirrorPulseStartupFailureTrace.ReadSite(exception).ToString()),
                new("failureKind", MirrorPulseStartupFailureTrace.ReadKind(exception)),
                new("failureResource", MirrorPulseStartupFailureTrace.ReadMissingResource(exception).ToString()),
                new("failureAssemblyNameSha256", MirrorPulseStartupFailureTrace.ReadMissingAssemblyNameSha256(exception) ?? string.Empty),
                new("failureRuntimeInformationVersion", MirrorPulseStartupFailureTrace.ReadRuntimeInformationBindingVersion(exception) ?? string.Empty),
                new("hresult", originalStartupFailure.HResult.ToString("X8", System.Globalization.CultureInfo.InvariantCulture))]));
    }
    catch (Exception logFailure) when (logFailure is not OutOfMemoryException)
    {
        // Preserve the original startup failure when local diagnostics are unavailable.
    }
    Console.Error.WriteLine($"{ProductInfo.Name} Host failed: {exception.Message}");
    if (exception is ConfigurationReadException) return ConfigurationReadException.HostExitCode;
    return exception is CatalogRecoveryException catalogFailure ? (int)catalogFailure.Kind : 1;
}
