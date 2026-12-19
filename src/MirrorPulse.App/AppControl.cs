using MirrorPulse.Control.Client;

namespace MirrorPulse.App;

internal static class AppControl
{
    private static readonly string InstalledHost = Path.Combine(AppContext.BaseDirectory, "host", "MirrorPulse.Host.exe");

    public static async Task EnsureReadyAsync(CancellationToken token)
    {
        if (!File.Exists(InstalledHost)) return;
        await using var startup = new MirrorPulseHostStartupCoordinator(options: new() { InstalledHostPath = InstalledHost });
        await startup.EnsureStartedAsync(token).ConfigureAwait(false);
        await Client.WaitForHostReadyAsync(token).ConfigureAwait(false);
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
