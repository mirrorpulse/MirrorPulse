using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using MirrorPulse.Core;

namespace MirrorPulse.App;

internal static class DesktopEntryPoint
{
#if !MIRRORPULSE_SHELL_PROBE
    [STAThread]
    private static void Main() => Run();
#endif

    internal static void Run()
    {
        DesktopStartupDiagnostics.Stage = "ProcessEntry";
        try { RunDesktop(); }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            DesktopStartupDiagnostics.Record(failure);
            throw;
        }
    }

    private static void RunDesktop()
    {
        DesktopStartupDiagnostics.Stage = "InitializeCom";
        WinRT.ComWrappersSupport.InitializeComWrappers();
        DesktopStartupDiagnostics.Stage = "ReadActivation";
        var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        DesktopStartupDiagnostics.Stage = "RegisterInstance";
        var owner = AppInstance.FindOrRegisterForKey(ProductInfo.Edition.IdentityPrefix);
        if (!owner.IsCurrent)
        {
            DesktopStartupDiagnostics.Stage = "RedirectActivation";
            if (activation is not null)
            {
                // The shell may have given this process permission to foreground a window.
                AllowSetForegroundWindow(owner.ProcessId);
                Redirect(owner, activation);
            }
            return;
        }

        // Receipt of a redirected activation can precede XAML startup.
        var pending = new System.Collections.Concurrent.ConcurrentQueue<AppActivationArguments>();
        DispatcherQueue? dispatcher = null;
        App? app = null;
        void Drain()
        {
            while (pending.TryDequeue(out var next))
                app!.HandleActivation(next);
        }

        void ForwardActivation(object? sender, AppActivationArguments next)
        {
            pending.Enqueue(next);
            Volatile.Read(ref dispatcher)?.TryEnqueue(Drain);
        }

        owner.Activated += ForwardActivation;
        try
        {
            DesktopStartupDiagnostics.Stage = "StartXaml";
            Application.Start(_ =>
            {
                DesktopStartupDiagnostics.Stage = "StartXamlCallback";
                var queue = DispatcherQueue.GetForCurrentThread();
                SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(queue));
                app = new App(activation);
                Volatile.Write(ref dispatcher, queue);
                queue.TryEnqueue(Drain);
            });
        }
        finally
        {
            owner.Activated -= ForwardActivation;
            owner.UnregisterKey();
        }
    }

    private static void Redirect(AppInstance owner, AppActivationArguments activation)
    {
        // The native entry point must carry STAThread. Keep COM dispatching until
        // the existing window owner accepts the payload.
        var redirect = Task.Run(() => owner.RedirectActivationToAsync(activation).AsTask());
        if (!redirect.IsCompleted)
        {
            var wait = ((IAsyncResult)redirect).AsyncWaitHandle;
            nint handle = wait.SafeWaitHandle.DangerousGetHandle();
            int result = CoWaitForMultipleObjects(CoWaitOptions.DispatchCalls | CoWaitOptions.DispatchWindowMessages,
                15_000, 1, ref handle, out _);
            GC.KeepAlive(wait);
            Marshal.ThrowExceptionForHR(result);
        }
        redirect.GetAwaiter().GetResult();
    }

    // Values from CWMO_FLAGS for CoWaitForMultipleObjects.
    [Flags]
    private enum CoWaitOptions : uint { DispatchCalls = 1, DispatchWindowMessages = 2 }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoWaitForMultipleObjects(CoWaitOptions flags, uint timeout, uint count,
        ref nint handles, out uint index);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
