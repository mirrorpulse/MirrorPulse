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
            if (activation is not null) Redirect(owner, activation);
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

        owner.Activated += (_, next) =>
        {
            pending.Enqueue(next);
            Volatile.Read(ref dispatcher)?.TryEnqueue(Drain);
        };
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

    private static void Redirect(AppInstance owner, AppActivationArguments activation)
    {
        // The native entry point must carry STAThread. Keep COM dispatching until
        // the existing window owner accepts the payload.
        var redirect = Task.Run(async () => await owner.RedirectActivationToAsync(activation));
        var wait = ((IAsyncResult)redirect).AsyncWaitHandle;
        nint handle = wait.SafeWaitHandle.DangerousGetHandle();
        int result = CoWaitForMultipleObjects(0, 15_000, 1, ref handle, out _);
        GC.KeepAlive(wait);
        Marshal.ThrowExceptionForHR(result);
        redirect.GetAwaiter().GetResult();
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoWaitForMultipleObjects(uint flags, uint timeout, uint count,
        ref nint handles, out uint index);
}
