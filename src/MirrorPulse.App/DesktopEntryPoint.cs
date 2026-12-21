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
        // The activation can carry COM objects owned by this STA. Keep its full
        // message loop running until WinAppSDK confirms delivery to the owner.
        var controller = DispatcherQueueController.CreateOnCurrentThread();
        var queue = controller.DispatcherQueue;
        SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(queue));
        Task? delivery = null;
        try
        {
            if (!queue.TryEnqueue(() => delivery = SendAsync()))
                throw new InvalidOperationException("The activation dispatcher rejected redirection.");

            queue.RunEventLoop();
            if (delivery?.IsCompleted != true)
                throw new InvalidOperationException("The activation dispatcher stopped before delivery completed.");
            delivery.GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(null);
            controller.ShutdownQueue();
        }

        async Task SendAsync()
        {
            try
            {
                DesktopStartupDiagnostics.Stage = "RedirectWait";
                await owner.RedirectActivationToAsync(activation).AsTask().WaitAsync(TimeSpan.FromSeconds(15));
                DesktopStartupDiagnostics.Stage = "RedirectDelivered";
            }
            finally { queue.EnqueueEventLoopExit(); }
        }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
