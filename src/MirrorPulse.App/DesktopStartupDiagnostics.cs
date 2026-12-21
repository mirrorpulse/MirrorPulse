using System.Globalization;

namespace MirrorPulse.App;

internal static class DesktopStartupDiagnostics
{
    internal const string FileName = "desktop-startup-failure.txt";
    internal static string Stage { get; set; } = "ProcessEntry";

    internal static void Record(Exception? failure)
    {
        if (Stage == "Ready") return;
        try
        {
            string root = Windows.Storage.ApplicationData.Current.LocalFolder.Path;
            string code = (failure?.HResult ?? 0).ToString("X8", CultureInfo.InvariantCulture);
            string type = failure?.GetType().FullName ?? "Unknown";
            File.WriteAllText(Path.Combine(root, FileName), $"{Stage} {type} {code}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.Runtime.InteropServices.COMException)
        {
            // Packaged startup may fail before local application data is available.
        }
    }
}
