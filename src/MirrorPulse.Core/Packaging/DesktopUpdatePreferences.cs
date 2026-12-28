using Microsoft.Win32;

namespace MirrorPulse.Core.Packaging;

public static class DesktopUpdatePreferences
{
    private const string Enabled = "AutomaticReleaseChecks";
    private const string LastAttempt = "LastReleaseCheckUtc";
    private const string LastNotice = "LastReleaseNotice";

    public static bool Automatic
    {
        get => DesktopUpdates.Current.Releases is not null && Read(Enabled) is null or 1;
        set => Write(Enabled, value ? 1 : 0);
    }

    internal static bool IsDue(DateTimeOffset now, long? previous) =>
        previous is null || now.ToUnixTimeSeconds() - previous >= 86400;

    // Only the single running desktop instance schedules automatic checks.
    // Record attempts before I/O so a restart or offline failure cannot create a retry loop.
    public static async Task<DesktopUpdateResult?> PollAsync(CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        if (!Automatic || !IsDue(now, Read(LastAttempt) as long?))
            return null;
        Write(LastAttempt, now.ToUnixTimeSeconds());
        var result = await DesktopUpdates.Current.CheckAsync(cancellationToken).ConfigureAwait(false);
        if (!Automatic || result.State != DesktopUpdateState.Available || result.Version == Read(LastNotice) as string)
            return null;
        return result;
    }

    public static void RecordNotice(string version) => Write(LastNotice, version);

    private static object? Read(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(ProductInfo.Edition.UserRegistryKey);
        return key?.GetValue(name);
    }

    private static void Write(string name, object value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(ProductInfo.Edition.UserRegistryKey);
        key.SetValue(name, value, value switch
        {
            int => RegistryValueKind.DWord,
            long => RegistryValueKind.QWord,
            _ => RegistryValueKind.String
        });
    }
}
