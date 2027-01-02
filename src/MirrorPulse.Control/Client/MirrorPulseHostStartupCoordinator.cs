using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Host;

namespace MirrorPulse.Control.Client;

/// <summary>
/// Candidate paths used by the Host starter. An installed path is trusted by the caller;
/// development paths require the explicit developer-mode switch.
/// </summary>
public sealed record MirrorPulseHostStartupOptions
{
    public string? InstalledHostPath { get; init; }

    public string? DevelopmentHostPath { get; init; }

    public bool DeveloperMode { get; init; }

    public TimeSpan StartTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(100);

    internal void Validate()
    {
        if (StartTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(StartTimeout));
        }

        if (PollInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(PollInterval));
        }
    }
}

/// <summary>
/// Starts the current-user Host and waits for its control channel.
/// </summary>
public sealed class MirrorPulseHostStartupCoordinator : IAsyncDisposable
{
    private readonly MirrorPulseHostLocator _locator;
    private readonly MirrorPulseHostStartupOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    public const int SyncLocationUnavailableExitCode = 49;

    internal static ControlError StartupExit(int exitCode)
    {
        if (exitCode == SyncLocationUnavailableExitCode)
            return new(MirrorPulseControlErrorCodes.SyncLocationUnavailable,
                "Reconnect the original drive and sync folder. Keep the catalog and files together and retry.",
                Core.Contracts.ErrorCategory.Storage, retryable: true);
        if (exitCode == ConfigurationReadException.HostExitCode)
            return new(ConfigurationReadException.Code, ConfigurationReadException.Guidance, Core.Contracts.ErrorCategory.Storage,
                retryable: true);
        var kind = (CatalogRecoveryKind)exitCode;
        if (Enum.IsDefined(kind))
            return new("mp.catalog." + kind, CatalogRecoveryGuidance.For(kind), Core.Contracts.ErrorCategory.Storage,
                retryable: kind == CatalogRecoveryKind.CatalogInUse);
        return new(MirrorPulseControlErrorCodes.HostStartFailed,
            "The MirrorPulse Host exited before it was ready.",
            Core.Contracts.ErrorCategory.Native, retryable: true);
    }

    public MirrorPulseHostStartupCoordinator(
        MirrorPulseHostLocator? locator = null,
        MirrorPulseHostStartupOptions? options = null)
    {
        _locator = locator ?? new MirrorPulseHostLocator();
        _options = options ?? new MirrorPulseHostStartupOptions();
        _options.Validate();
    }

    public string PipeName => _locator.PipeName;

    public const string BackupComplete = "A verified catalog copy is in this edition’s private state folder (product.db.recovery-*.backup). " +
        "Keep it private. It contains no file content backup and remains after uninstall.";

    public Task BackupCatalogAsync(CancellationToken token) => RunMaintenanceAsync(["--backup-catalog"], token);

    public Task SelectSyncDirectoryAsync(string path, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return RunMaintenanceAsync(["--select-root", path], token);
    }

    private async Task RunMaintenanceAsync(string[] arguments, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        token.ThrowIfCancellationRequested();
        string executable = ResolveExecutablePath();
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = Path.GetDirectoryName(executable) ?? AppContext.BaseDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };
            foreach (var argument in arguments) info.ArgumentList.Add(argument);
            using var process = Process.Start(info) ?? throw new InvalidOperationException("The maintenance process did not start.");
            Task drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null, CancellationToken.None);
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            await drain.ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new MirrorPulseControlException(StartupExit(process.ExitCode));
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            throw new MirrorPulseControlException(new ControlError(MirrorPulseControlErrorCodes.HostStartFailed,
                arguments.Length == 1 ? "Could not verify a private catalog backup. Keep the original files and contact support." : "Cannot select this sync directory.",
                Core.Contracts.ErrorCategory.Storage));
        }
    }

    public async Task EnsureStartedAsync(CancellationToken cancellationToken = default)
    {
        using var launched = await OpenChannelAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Observe only this call's launch. A listener may open before initialization fails.</summary>
    public async Task<MirrorPulseHostStatus> EnsureReadyAsync(MirrorPulseControlClient client, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var launched = await OpenChannelAsync(cancellationToken).ConfigureAwait(false);
        return await client.WaitForHostReadyAsync(() => launched is { HasExited: true } ? launched.ExitCode : null,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<Process?> OpenChannelAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (await _locator.IsRunningAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        Process? process = null;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string pipeIdentity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(PipeName.ToUpperInvariant())));
            using var owner = CurrentUserOwnerLock.Create("host-startup-" + pipeIdentity);
            var lockWait = Stopwatch.StartNew();
            while (!owner.TryAcquire(TimeSpan.Zero))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (lockWait.Elapsed >= _options.StartTimeout)
                    throw new MirrorPulseControlException(new ControlError(
                        MirrorPulseControlErrorCodes.HostStartTimeout,
                        "Another client did not complete Host startup before the startup timeout.",
                        MirrorPulse.Core.Contracts.ErrorCategory.Network, retryable: true));
                // Another client can still own startup after the Host opens the pipe.
                // Observe readiness without competing to launch a second process.
                var remaining = _options.StartTimeout - lockWait.Elapsed;
                if (remaining > TimeSpan.Zero && await _locator.IsRunningAsync(
                        remaining < _options.PollInterval ? remaining : _options.PollInterval,
                        cancellationToken).ConfigureAwait(false))
                    return null;
            }

            if (await _locator.IsRunningAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            string executable = ResolveExecutablePath();
            try
            {
                process = Process.Start(new ProcessStartInfo
                {
                    FileName = executable,
                    // The Host outlives this CLI invocation. Shell execution keeps its
                    // console handles separate, so a caller piping `mp` output does not
                    // wait forever for the Host to close the inherited pipe.
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = Path.GetDirectoryName(executable) ?? AppContext.BaseDirectory,
                }) ?? throw new InvalidOperationException("The Host process did not start.");
            }
            catch (Exception exception) when (exception is not OperationCanceledException &&
                                               exception is not StackOverflowException &&
                                               exception is not OutOfMemoryException)
            {
                throw new MirrorPulseControlException(
                    new ControlError(
                        MirrorPulseControlErrorCodes.HostStartFailed,
                        "The MirrorPulse Host process could not be started.",
                        MirrorPulse.Core.Contracts.ErrorCategory.Native,
                        retryable: true));
            }

            // Initialization belongs to the edition once launched. A caller
            // deadline or Ctrl+C stops only this observer.
            var startup = Stopwatch.StartNew();
            while (startup.Elapsed < _options.StartTimeout)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (process.HasExited)
                {
                    throw new MirrorPulseControlException(StartupExit(process.ExitCode));
                }

                if (await _locator.IsRunningAsync(
                        _options.PollInterval, cancellationToken).ConfigureAwait(false))
                {
                    return process;
                }

                await Task.Delay(_options.PollInterval, cancellationToken).ConfigureAwait(false);
            }

            throw new MirrorPulseControlException(
                new ControlError(
                    MirrorPulseControlErrorCodes.HostStartTimeout,
                    "The MirrorPulse Host did not open its control channel before the startup timeout.",
                    MirrorPulse.Core.Contracts.ErrorCategory.Network,
                    retryable: true));
        }
        catch
        {
            process?.Dispose();
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            _gate.Dispose();
        }
        return ValueTask.CompletedTask;
    }

    public string ResolveExecutablePath()
    {
        if (!string.IsNullOrWhiteSpace(_options.InstalledHostPath))
        {
            return ValidateCandidate(_options.InstalledHostPath, trusted: true);
        }

        if (!_options.DeveloperMode)
        {
            throw new MirrorPulseControlException(
                new ControlError(
                    MirrorPulseControlErrorCodes.HostPathUntrusted,
                    "A development Host path requires developer mode.",
                    MirrorPulse.Core.Contracts.ErrorCategory.Authorization));
        }

        string candidate = _options.DevelopmentHostPath ??
            Path.Combine(AppContext.BaseDirectory, "MirrorPulse.Host.exe");
        return ValidateCandidate(candidate, trusted: false);
    }

    private static string ValidateCandidate(string candidate, bool trusted)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(candidate);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            throw new MirrorPulseControlException(
                new ControlError(
                    MirrorPulseControlErrorCodes.HostExecutableNotFound,
                    "The configured MirrorPulse Host path is invalid.",
                    MirrorPulse.Core.Contracts.ErrorCategory.Validation));
        }

        if (!trusted && !string.Equals(Path.GetExtension(fullPath), ".exe", StringComparison.OrdinalIgnoreCase))
        {
            throw new MirrorPulseControlException(
                new ControlError(
                    MirrorPulseControlErrorCodes.HostPathUntrusted,
                    "A development Host path must point to an executable.",
                    MirrorPulse.Core.Contracts.ErrorCategory.Authorization));
        }

        if (!File.Exists(fullPath))
        {
            throw new MirrorPulseControlException(
                new ControlError(
                    MirrorPulseControlErrorCodes.HostExecutableNotFound,
                    "The configured MirrorPulse Host executable was not found.",
                    MirrorPulse.Core.Contracts.ErrorCategory.Validation));
        }

        return fullPath;
    }
}
