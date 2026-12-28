using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using MirrorPulse.Core;

namespace MirrorPulse.App;

internal static class DesktopEntryPoint
{
    private static readonly NamedWaitHandleOptions WindowWakeScope = new() { CurrentUserOnly = true, CurrentSessionOnly = true };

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
            var request = DesktopActivation.Capture(activation);
            if (activation is null || request.Startup) return;
            // The shell may have given this process permission to foreground a window.
            AllowSetForegroundWindow(owner.ProcessId);
            if (activation.Kind == ExtendedActivationKind.Launch && request.ConflictId is null && request.PackagePath is null)
            {
                DesktopStartupDiagnostics.Stage = "WakeWindow";
                WakeWindow(owner.ProcessId);
                return;
            }

            DesktopStartupDiagnostics.Stage = "RedirectActivation";
            Redirect(owner, activation);
            return;
        }

        // Receipt of a redirected activation can precede XAML startup.
        var initial = DesktopActivation.Capture(activation);
        var pending = new System.Collections.Concurrent.ConcurrentQueue<DesktopActivation>();
        int wakeRequested = 0;
        DispatcherQueue? dispatcher = null;
        App? app = null;
        void Drain()
        {
            if (Interlocked.Exchange(ref wakeRequested, 0) != 0)
                app!.HandleLaunchRequest();
            while (pending.TryDequeue(out var next))
                app!.HandleActivation(next);
        }

        void ForwardActivation(object? sender, AppActivationArguments next)
        {
            // WinRT argument objects belong to the activation callback. Copy the
            // selected immutable data before returning and before dispatching to XAML.
            pending.Enqueue(DesktopActivation.Capture(next));
            Volatile.Read(ref dispatcher)?.TryEnqueue(Drain);
        }

        owner.Activated += ForwardActivation;
        RegisteredWaitHandle? wake = null;
        try
        {
            DesktopStartupDiagnostics.Stage = "ListenForWindowWake";
            using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, WakeName(owner.ProcessId), WindowWakeScope);
            wake = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) =>
            {
                Interlocked.Exchange(ref wakeRequested, 1);
                Volatile.Read(ref dispatcher)?.TryEnqueue(Drain);
            }, null, Timeout.Infinite, executeOnlyOnce: false);
            DesktopStartupDiagnostics.Stage = "StartXaml";
            Application.Start(_ =>
            {
                DesktopStartupDiagnostics.Stage = "StartXamlCallback";
                var queue = DispatcherQueue.GetForCurrentThread();
                SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(queue));
                app = new App(initial);
                Volatile.Write(ref dispatcher, queue);
                queue.TryEnqueue(Drain);
            });
        }
        finally
        {
            wake?.Unregister(null);
            owner.Activated -= ForwardActivation;
            owner.UnregisterKey();
        }
    }

    private static string WakeName(uint processId) => $"{ProductInfo.Edition.IdentityPrefix}-window-v1-{processId}";

    private static void WakeWindow(uint processId)
    {
        // The first launcher can claim its AppInstance key before publishing the event.
        string name = WakeName(processId);
        long deadline = Environment.TickCount64 + 5_000;
        do
        {
            if (EventWaitHandle.TryOpenExisting(name, WindowWakeScope, out var signal))
            {
                using (signal)
                {
                    if (!signal.Set()) break;
                }
                DesktopStartupDiagnostics.Stage = "WindowWakeSent";
                return;
            }
            Thread.Sleep(25);
        } while (Environment.TickCount64 < deadline);
        throw new TimeoutException("The existing MirrorPulse process did not publish its window signal.");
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
