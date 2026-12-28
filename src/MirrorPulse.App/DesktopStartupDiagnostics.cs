using System.Globalization;
using MirrorPulse.Core;

namespace MirrorPulse.App;

internal static class DesktopStartupDiagnostics
{
    private static readonly Lazy<string?> StatusPath = new(ResolveStatusPath);
    private static string _stage = "ProcessEntry";

    internal static string Stage
    {
        set
        {
            _stage = value;
            Write(value);
        }
    }

    internal static void Record(Exception? failure)
    {
        if (_stage == "Ready") return;
        string code = (failure?.HResult ?? 0).ToString("X8", CultureInfo.InvariantCulture);
        string type = failure?.GetType().FullName ?? "Unknown";
        Write($"{_stage} {type} {code}");
    }

    internal static void RecordTray(string status)
    {
        try
        {
            if (StatusPath.Value is { } path)
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(path)!, "desktop-tray-status.txt"),
                    Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + " " + status);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { }
    }

    private static void Write(string observation)
    {
        try
        {
            if (StatusPath.Value is { } path)
                File.WriteAllText(path, Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + " " + observation);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Desktop startup may fail before local application data is available.
        }
    }

    private static string? ResolveStatusPath()
    {
        // Do not depend on WinRT or XAML to report a failure in their initialization.
        string directory = Path.Combine(ProductInfo.Edition.DataDirectory, "diagnostics");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, "desktop-startup-status.txt");
    }
}
