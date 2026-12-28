using Microsoft.Win32;
using MirrorPulse.Core;
using Windows.ApplicationModel;

namespace MirrorPulse.Host;

internal static class EditionStartup
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";

    internal static Task<StartupTaskState?> ReadAsync(bool? requested = null) =>
        Task.FromResult(Read(requested));

    private static StartupTaskState? Read(bool? requested)
    {
        var edition = ProductInfo.Edition;
        var app = Path.Combine(edition.InstallationDirectory, "MirrorPulse.App.exe");
        var command = $"\"{app}\" --startup";
        using var installation = Registry.CurrentUser.OpenSubKey(edition.UserRegistryKey + @"\Install");
        if (!string.Equals(installation?.GetValue("App") as string, app, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
                Path.Combine(edition.InstallationDirectory, "host"), StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(app) || command.Length > 260)
        {
            if (requested.HasValue) throw new InvalidOperationException("Startup requires an installed edition.");
            return null;
        }

        using var existing = Registry.CurrentUser.OpenSubKey(Run);
        var value = existing?.GetValue(edition.IdentityPrefix, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (value is not null && !command.Equals(value))
        {
            if (requested.HasValue) throw new InvalidOperationException("Another startup entry uses this name.");
            return null;
        }
        if (requested is bool enable && enable != (value is not null))
        {
            using var key = Registry.CurrentUser.CreateSubKey(Run);
            if (enable) key.SetValue(edition.IdentityPrefix, command, RegistryValueKind.String);
            else key.DeleteValue(edition.IdentityPrefix);
            return Read(null);
        }
        return value is null ? StartupTaskState.Disabled : StartupTaskState.Enabled;
    }

    internal static void RemoveOwnedEntry()
    {
        var edition = ProductInfo.Edition;
        var app = Path.Combine(edition.InstallationDirectory, "MirrorPulse.App.exe");
        using var run = Registry.CurrentUser.OpenSubKey(Run, writable: true);
        if (run?.GetValue(edition.IdentityPrefix, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string value &&
            value == $"\"{app}\" --startup")
            run.DeleteValue(edition.IdentityPrefix);
    }

    internal static bool IsEnabled(StartupTaskState? state) =>
        state is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
}
