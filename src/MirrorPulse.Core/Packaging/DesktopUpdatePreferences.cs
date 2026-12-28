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

    // AppInstance selects a window per session. Serialize the short reservation
    // across sessions of the same account, without holding a mutex during HTTP.
    public static Task<DesktopUpdateResult?> PollAsync(CancellationToken cancellationToken) =>
        PollAsync(DesktopUpdates.Current, DateTimeOffset.UtcNow, Read, Write, cancellationToken);

    internal static async Task<DesktopUpdateResult?> PollAsync(DesktopUpdates source, DateTimeOffset now,
        Func<string, object?> read, Action<string, object> write, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (source.Releases is null)
            return null;

        using var gate = new Mutex(false, ProductInfo.Edition.IdentityPrefix + "-ReleaseCheck",
            new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = false });
        try
        {
            if (!gate.WaitOne(TimeSpan.Zero)) return null;
        }
        catch (AbandonedMutexException) { }
        try
        {
            if (read(Enabled) is not (null or 1) || !IsDue(now, read(LastAttempt) as long?))
                return null;
            write(LastAttempt, now.ToUnixTimeSeconds());
        }
        finally { gate.ReleaseMutex(); }

        var result = await source.CheckAsync(cancellationToken).ConfigureAwait(false);
        if (read(Enabled) is not (null or 1) || result.State != DesktopUpdateState.Available ||
            result.Version == read(LastNotice) as string)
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
