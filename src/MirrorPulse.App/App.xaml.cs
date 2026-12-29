using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppLifecycle;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Core;
using MirrorPulse.Core.Configuration;
using MirrorPulse.Core.Conflicts;
using MirrorPulse.Core.Host;
using Windows.ApplicationModel.Activation;

namespace MirrorPulse.App;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001",
    Justification = "The tray belongs to the window and is released by the window's Closed event.")]
public partial class App : Application
{
    private readonly DesktopActivation? _initialActivation;
    private MainWindow? _window;
    private Window? _unsupportedWindow;
    private NotificationAreaIcon? _tray;
    private DesktopActivation? _pendingActivation;
    private bool _ready;
    private bool _quitting;
    private bool _exitConfirmed;
    private bool _windowShown;
    private bool _manualLaunchPending;
    internal MainWindow CurrentWindow => _window ?? throw new InvalidOperationException(
        "The MirrorPulse window has not been created.");
    private DispatcherQueueTimer? _notificationTimer;
    private readonly HashSet<string> _shownNotifications = new(StringComparer.Ordinal);
    private bool _checkingNotifications;

    public App() : this(null) { }

    internal App(DesktopActivation? initialActivation)
    {
        _initialActivation = initialActivation;
        DesktopStartupDiagnostics.Stage = "InitializeApplication";
        UnhandledException += (_, args) => DesktopStartupDiagnostics.Record(args.Exception);
#if MIRRORPULSE_SHELL_PROBE
        MirrorPulsePackagedShellProbeProgress.RecordFromEnvironment(MirrorPulsePackagedShellProbeStage.AppConstructing);
#endif
        InitializeComponent();
        DesktopStartupDiagnostics.Stage = "SelectProductLanguage";
        var text = AppLanguage.Text;
        DesktopStartupDiagnostics.Stage = "LoadProductCatalog";
        _ = text.Strings;
#if MIRRORPULSE_SHELL_PROBE
        MirrorPulsePackagedShellProbeProgress.RecordFromEnvironment(MirrorPulsePackagedShellProbeStage.AppInitialized);
#endif
    }

    protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
#if MIRRORPULSE_SHELL_PROBE
        MirrorPulsePackagedShellProbeProgress.RecordFromEnvironment(MirrorPulsePackagedShellProbeStage.AppLaunched);
#endif
        if (!MirrorPulsePlatform.IsCurrentSupported())
        {
            var close = new Button { Content = AppLanguage.Get("Common.Close") };
            var unsupported = _unsupportedWindow = new Window
            {
                Title = ProductInfo.Name,
                Content = new StackPanel
                {
                    Language = AppLanguage.Text.Locale.Value,
                    FlowDirection = AppLanguage.Text.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                    Padding = new Thickness(32),
                    Spacing = 16,
                    Children = { new TextBlock { Text = ControlMessageText.Describe("mp.platform.unsupported", AppLanguage.Text),
                        TextWrapping = TextWrapping.Wrap }, close },
                },
            };
            close.Click += (_, _) => _unsupportedWindow?.Close();
            unsupported.Closed += (_, _) => Exit();
            unsupported.Activate();
            return;
        }
#if MIRRORPULSE_SHELL_PROBE
        string? probeResult = Environment.GetEnvironmentVariable("MIRRORPULSE_PACKAGED_SHELL_PROBE_RESULT");
        if (!string.IsNullOrWhiteSpace(probeResult))
        {
            MirrorPulsePackagedShellProbeProgress.Record(probeResult, MirrorPulsePackagedShellProbeStage.ProbeSelected);
            _ = MirrorPulsePackagedShellProbe.RunAsync(probeResult, this);
            return;
        }
#endif
        DesktopStartupDiagnostics.Stage = "CreateWindow";
        MainWindow window;
        try { window = _window = new MainWindow(); }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            DesktopStartupDiagnostics.Record(failure);
            throw;
        }
        DesktopStartupDiagnostics.Stage = "RegisterTray";
        var tray = _tray = new NotificationAreaIcon(WinRT.Interop.WindowNative.GetWindowHandle(window),
            () => window.DispatcherQueue.TryEnqueue(() =>
            {
                if (_quitting || _window != window) return;
                ShowWindow();
                _tray?.RequestForeground();
            }));
        window.AppWindow.Closing += (_, closing) =>
        {
            if (_exitConfirmed) return;
            closing.Cancel = true;
            if (!_quitting) window.AppWindow.Hide();
        };
        window.Closed += (_, _) =>
        {
            _notificationTimer?.Stop();
            tray.Dispose();
            Exit();
        };
        DesktopStartupDiagnostics.Stage = "ShowWindow";
        _pendingActivation ??= _initialActivation;
        if (_manualLaunchPending || _pendingActivation?.Startup != true || !tray.IsRegistered)
            ShowWindow();
        _manualLaunchPending = false;
        tray.EnsureRegistered();
        _notificationTimer = window.DispatcherQueue.CreateTimer();
        _notificationTimer.Interval = TimeSpan.FromSeconds(2);
        _notificationTimer.Tick += NotificationTimer_Tick;
        _notificationTimer.Start();
        DesktopStartupDiagnostics.Stage = "StartHost";
        if (!await window.StartAsync()) return;
        _ready = true;
        DesktopStartupDiagnostics.Stage = "Navigate";
        if (!NavigateFromActivation(_pendingActivation)) window.NavigateHome();
        _pendingActivation = null;
        DesktopStartupDiagnostics.Stage = "Ready";
        _ = window.MonitorReleasesAsync();
    }

    internal void HandleActivation(DesktopActivation activation)
    {
        if (_quitting || activation.Startup) return;
        if (_unsupportedWindow is { } unsupported)
        {
            unsupported.Activate();
            return;
        }
        ShowWindow();
        if (!_ready)
        {
            if (_pendingActivation is null || activation.PackagePath is not null || activation.ConflictId is not null ||
                _pendingActivation.Startup)
                _pendingActivation = activation;
            return;
        }
        NavigateFromActivation(activation);
    }

    internal void HandleLaunchRequest()
    {
        if (_quitting) return;
        _manualLaunchPending = _window is null;
        if (_unsupportedWindow is { } unsupported) unsupported.Activate();
        else ShowWindow();
    }

    private bool NavigateFromActivation(DesktopActivation? activation)
    {
        if (activation?.ConflictId is Guid id)
        {
            _shownNotifications.Add(id.ToString("D"));
            CurrentWindow.NavigateToConflict(id);
            return true;
        }
        if (activation?.PackagePath is { } path)
        {
            CurrentWindow.NavigateToAdapterInstall(path);
            return true;
        }
        return false;
    }

    private void ShowWindow()
    {
        if (_quitting || _window is null) return;
        if (_windowShown)
        {
            _tray?.RestoreWindow();
            _window.AppWindow.Show();
        }
        _window.Activate();
        _windowShown = true;
    }

    internal async Task StopSyncAndExitAsync()
    {
        if (_quitting) return;
        _quitting = true;
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await AppControl.StopAsync(deadline.Token);
            CloseAfterMaintenance();
        }
        finally { _quitting = false; }
    }

    internal void CloseAfterMaintenance()
    {
        _exitConfirmed = true;
        CurrentWindow.Close();
    }

    private async void NotificationTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        _tray?.EnsureRegistered();
        // Do not cover an active review with another modal. Leave unseen IDs
        // pending so they can be presented when the user leaves the center.
        if (!_ready || _quitting || _checkingNotifications || _window is null || _window.IsReviewingConflicts ||
            _tray?.IsWindowVisible != true)
            return;

        _checkingNotifications = true;
        try
        {
            MirrorPulseAppStatusResponse status = await AppControl.Client.GetStatusAsync();
            if (_quitting || _tray?.IsWindowVisible != true) return;
            await _window.ObserveStatusAsync(status);
            _shownNotifications.IntersectWith(status.Notifications.Where(item => !item.Snoozed).Select(item => item.ConflictId));
            MirrorPulseAppNotification? next = status.Notifications.FirstOrDefault(item =>
                !item.Snoozed && !_shownNotifications.Contains(item.ConflictId));
            if (next is null || _quitting || _window.IsReviewingConflicts || _tray?.IsWindowVisible != true)
                return;

            bool snooze = await _window.ShowConflictNotificationAsync(next);
            if (snooze)
                await AppControl.Client.SnoozeConflictAsync(Guid.Parse(next.ConflictId));

            _shownNotifications.Add(next.ConflictId);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // The Host may be offline while WinUI remains open; the next tick retries.
        }
        finally { _checkingNotifications = false; }
    }
}

internal sealed record DesktopActivation(bool Startup = false, Guid? ConflictId = null, string? PackagePath = null)
{
    internal static DesktopActivation Capture(AppActivationArguments? activation)
    {
        if (activation?.Kind == ExtendedActivationKind.Launch && activation.Data is ILaunchActivatedEventArgs launch)
        {
            string command = launch.Arguments.Trim();
            // AppInstance can include the executable in a redirected Win32 command line.
            if (Environment.ProcessPath is { } image)
            {
                foreach (var prefix in new[] { $"\"{image}\" ", image + " " })
                    if (command.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        command = command[prefix.Length..].TrimStart();
            }
            if (command == "--startup") return new(Startup: true);
            if (command.StartsWith("--open ", StringComparison.Ordinal))
            {
                string target = command[7..].Trim();
                if (target.Length >= 2 && target[0] == '"' && target[^1] == '"') target = target[1..^1];
                if (target.Contains('"', StringComparison.Ordinal)) return new();
                if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && ConflictNavigation.TryRead(uri, out var conflict))
                    return new(ConflictId: conflict);
                if (Path.IsPathFullyQualified(target) && target.EndsWith(".mpadapter", StringComparison.OrdinalIgnoreCase))
                    return new(PackagePath: target);
            }
        }
        if (activation?.Kind == ExtendedActivationKind.Protocol &&
            activation.Data is IProtocolActivatedEventArgs protocol && ConflictNavigation.TryRead(protocol.Uri, out var id))
            return new(ConflictId: id);
        if (activation?.Kind == ExtendedActivationKind.File && activation.Data is IFileActivatedEventArgs files)
        {
            string? path = files.Files.Select(file => file.Path).FirstOrDefault(path =>
                string.Equals(Path.GetExtension(path), ".mpadapter", StringComparison.OrdinalIgnoreCase));
            if (path is not null) return new(PackagePath: path);
        }
        return new();
    }
}
