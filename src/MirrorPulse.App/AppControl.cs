using MirrorPulse.Control.Client;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Core.Host;

namespace MirrorPulse.App;

internal static class AppControl
{
    private static readonly string InstalledHost = Path.Combine(AppContext.BaseDirectory, "host", "MirrorPulse.Host.exe");
    private static readonly SemaphoreSlim Lifecycle = new(1, 1);
    private static bool _stopped;

    public static async Task EnsureReadyAsync(CancellationToken token)
    {
        if (!File.Exists(InstalledHost)) return;
        await Lifecycle.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_stopped) return;
            await using var startup = new MirrorPulseHostStartupCoordinator(options: new() { InstalledHostPath = InstalledHost });
            await startup.EnsureStartedAsync(token).ConfigureAwait(false);
            await Client.WaitForHostReadyAsync(token).ConfigureAwait(false);
        }
        finally { Lifecycle.Release(); }
    }

    public static async Task StopAsync(CancellationToken token)
    {
        await Lifecycle.WaitAsync(token).ConfigureAwait(false);
        try
        {
            try
            {
                var receipt = await Client.StopHostAsync(cancellationToken: token).ConfigureAwait(false);
                await MirrorPulseHostExit.WaitAsync(receipt.ProcessId, TimeSpan.FromSeconds(45), token).ConfigureAwait(false);
            }
            catch (MirrorPulseControlException error) when (error.Error.Code == MirrorPulseControlErrorCodes.HostUnavailable)
            {
                // A broken pipe alone is insufficient: the Host may still be starting or stopping.
                using var lease = MirrorPulseHostLease.CreateDefault();
                if (!lease.TryAcquire(TimeSpan.Zero)) throw;
            }
            _stopped = true;
        }
        finally { Lifecycle.Release(); }
    }

    public static async Task BackupCatalogAsync(CancellationToken token)
    {
        await using var startup = new MirrorPulseHostStartupCoordinator(options: new() { InstalledHostPath = InstalledHost });
        await startup.BackupCatalogAsync(token);
    }

    public static MirrorPulseControlClient Client { get; } = CreateClient();

    private static MirrorPulseControlClient CreateClient()
    {
        return new MirrorPulseControlClient(new()
        {
            GetExpectedHostExecutablePath = File.Exists(InstalledHost) ? () => InstalledHost : null,
        });
    }
}
