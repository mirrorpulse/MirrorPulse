using System.Runtime.InteropServices;
using System.Text.Json;

namespace MirrorPulse.CfSharp.CrashProbe;

public sealed record NamespaceMutationProbeResult(bool Completed, int? HResult, string? ErrorType);

/// <summary>Exercises user-process namespace callbacks only in a marked disposable fixture.</summary>
public static class NamespaceMutationProbe
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellOperation
    {
        public nint Window;
        public uint Operation;
        public string From;
        public nint To;
        public ushort Flags;
        public int Aborted;
        public nint Mappings;
        public nint Title;
    }

    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref ShellOperation operation);

    public static Task<int> RunAsync(string directory, string mode)
    {
        string root = Path.GetFullPath(directory);
        string prefix = Path.Combine(Path.GetTempPath(), "MirrorPulse-native-tests") + Path.DirectorySeparatorChar;
        if (Environment.GetEnvironmentVariable("MIRRORPULSE_NATIVE_TEST") != "1" ||
            !root.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParseExact(Path.GetFileName(root), "N", out _) ||
            !File.Exists(Path.Combine(root, ".mp-namespace-fixture")) ||
            mode is not ("delete-empty" or "delete-tree" or "rename" or "delete-child" or "rename-child" or "replace-child" or "move-out-child" or "recycle-child" or "backup-child"))
            return Task.FromResult(2);
        string path = Path.Combine(root, "sync", "Docs");
        NamespaceMutationProbeResult result;
        try
        {
            if (mode == "rename") Directory.Move(path, Path.Combine(root, "sync", "Renamed"));
            else if (mode == "recycle-child")
            {
                // Shell delete with undo, silent, no confirmation and no error UI.
                string file = Path.Combine(path, "Nested", "unsent.txt");
                if (!File.Exists(file) || new FileInfo(file).Length != 3) return Task.FromResult(2);
                var operation = new ShellOperation { Operation = 3, From = file + "\0\0", Flags = 0x454 };
                int status = SHFileOperationW(ref operation);
                if (status != 0 || operation.Aborted != 0)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new NamespaceMutationProbeResult(false, status, "ShellOperation")));
                    return Task.FromResult(0);
                }
            }
            else if (mode == "move-out-child") File.Move(Path.Combine(path, "Nested", "unsent.txt"), Path.Combine(root, "outside.txt"));
            else if (mode == "delete-child") File.Delete(Path.Combine(path, "Nested", "unsent.txt"));
            else if (mode == "rename-child") File.Move(Path.Combine(path, "Nested", "unsent.txt"), Path.Combine(path, "Nested", "Renamed.txt"));
            else if (mode == "backup-child")
            {
                string target = Path.Combine(path, "Nested", "unsent.txt");
                File.Replace(Path.Combine(path, "Nested", "replacement.tmp"), target, target + ".bak");
            }
            else if (mode == "replace-child") File.Move(Path.Combine(path, "Nested", "replacement.tmp"), Path.Combine(path, "Nested", "unsent.txt"), overwrite: true);
            else Directory.Delete(path, recursive: mode == "delete-tree");
            result = new(true, null, null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            result = new(false, exception.HResult, exception.GetType().Name);
        }
        Console.WriteLine(JsonSerializer.Serialize(result));
        return Task.FromResult(0);
    }
}
