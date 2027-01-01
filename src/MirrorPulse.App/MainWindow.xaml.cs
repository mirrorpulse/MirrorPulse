using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using MirrorPulse.Control.Client;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Core;
using MirrorPulse.Core.Host;
using MirrorPulse.Core.Packaging;

namespace MirrorPulse.App;

public sealed partial class MainWindow : Window
{
    private readonly CancellationToken _windowLifetime;
    private Guid? _operation;
    private bool _starting;
    private bool _canBackUpCatalog;
    private bool _waitingForHost;
    private int _startupAttempt;

    public MainWindow()
    {
        DesktopStartupDiagnostics.Stage = "LoadWindowXaml";
        InitializeComponent();
        DesktopStartupDiagnostics.Stage = "WindowLanguage";
        WindowLayout.Language = AppLanguage.Text.Locale.Value;
        WindowLayout.FlowDirection = AppLanguage.Text.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        DesktopStartupDiagnostics.Stage = "WindowTitle";
        Title = AppTitleBar.Title = ProductInfo.Name;
        DesktopStartupDiagnostics.Stage = "WindowTitleBar";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        WindowLayout.ActualThemeChanged += (_, _) => UpdateCaptionTheme();
        WindowLayout.Loaded += (_, _) =>
        {
            UpdateCaptionTheme();
            WindowLayout.XamlRoot.Changed += (_, _) => UpdateWindowLimits();
            UpdateWindowLimits();
        };
        DesktopStartupDiagnostics.Stage = "WindowIcon";
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        DesktopStartupDiagnostics.Stage = "WindowNavigation";
        if (ProductInfo.Edition.DirectAdapterId is not null) Shell.MenuItems.Remove(AdaptersRoute);
        AppTitleBar.BackRequested += (_, _) => GoBack();
        AppTitleBar.PaneToggleRequested += (_, _) => Shell.IsPaneOpen = !Shell.IsPaneOpen;
        Shell.SizeChanged += (_, args) => UpdatePane(args.NewSize.Width);
        Shell.ItemInvoked += (_, args) => OpenRoute(args.InvokedItemContainer);
        RootFrame.Navigated += (_, args) =>
        {
            if (_starting)
            {
                Starting.Visibility = Visibility.Collapsed;
                StartupRing.IsActive = false;
                if (args.Content is AboutPage about) about.SetHostPending(true);
            }
            if (args.Content is InstanceConfigurationPage && RootFrame.BackStack.LastOrDefault()?.SourcePageType == typeof(AdapterInstallPage))
                RootFrame.BackStack.RemoveAt(RootFrame.BackStack.Count - 1);
            AppTitleBar.IsBackButtonEnabled = RootFrame.CanGoBack;
            var parent = RootFrame.BackStack.LastOrDefault()?.SourcePageType;
            bool child = args.Content is QuickStartPage or InstanceConfigurationPage or DeveloperModePage or AdapterInstallPage;
            ParentLabel.Visibility = child && parent is not null ? Visibility.Visible : Visibility.Collapsed;
            var route = RouteFor(child ? RootFrame.BackStack.Reverse().Select(entry => entry.SourcePageType)
                .FirstOrDefault(page => RouteFor(page) is not null) : args.SourcePageType) ?? HomeRoute;
            Shell.SelectedItem = route;
            ParentLabel.Text = parent == typeof(QuickStartPage) ? AppLanguage.Get("QuickStart.Title") : route.Content.ToString();
        };
        var lifetime = new CancellationTokenSource();
        _windowLifetime = lifetime.Token;
        Closed += (_, _) =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
        };
        Shell.IsEnabled = false;
    }

    private NavigationViewItem? RouteFor(Type? page) =>
        page == typeof(MainPage) ? HomeRoute :
        page == typeof(NotificationsPage) ? ConflictRoute :
        page == typeof(MarketPage) ? MarketRoute :
        page == typeof(AboutPage) ? AboutRoute :
        page == typeof(StartupSettingsPage) ? SettingsRoute :
        page == typeof(InstalledAdaptersPage) ? AdaptersRoute : null;

    internal static void FinishPage(Frame frame, object? createdInstance = null)
    {
        if (!frame.CanGoBack)
        {
            frame.Navigate(typeof(MainPage));
            frame.BackStack.Clear();
            ((App)Application.Current).CurrentWindow.AppTitleBar.IsBackButtonEnabled = false;
            return;
        }
        if (createdInstance is not null && frame.BackStack[^1].SourcePageType == typeof(QuickStartPage))
            frame.BackStack[^1] = new Microsoft.UI.Xaml.Navigation.PageStackEntry(typeof(QuickStartPage), createdInstance, null);
        frame.GoBack();
        frame.ForwardStack.Clear();
    }

    internal async Task<bool> StartAsync()
    {
        if (_starting || _windowLifetime.IsCancellationRequested) return false;
        _starting = true;
        _startupAttempt++;
        _waitingForHost = false;
        bool initial = RootFrame.Content is null;
        Starting.Visibility = initial ? Visibility.Visible : Visibility.Collapsed;
        StartupRing.IsActive = initial;
        try
        {
            if (!await SelectInitialDirectoryAsync())
            {
                ((App)Application.Current).CloseAfterMaintenance();
                return false;
            }
            if (initial && !_windowLifetime.IsCancellationRequested)
            {
                // The local pages can be used before the SDK and the deployment roots are ready.
                HomeRoute.IsEnabled = ConflictRoute.IsEnabled = AdaptersRoute.IsEnabled = SettingsRoute.IsEnabled = false;
                Shell.IsEnabled = true;
            }
            await AppControl.EnsureReadyAsync(_windowLifetime);
            var settings = await AppControl.Client.GetSettingsAsync(_windowLifetime);
            if (!_windowLifetime.IsCancellationRequested)
            {
                ApplyTheme(settings.Theme);
                RecoveryBar.IsOpen = false;
            }
        }
        catch (OperationCanceledException) when (_windowLifetime.IsCancellationRequested) { }
        catch (MirrorPulseControlException failure)
        {
            if (!_windowLifetime.IsCancellationRequested)
                ShowStartupFailure(ControlMessageText.Describe(failure.Error.Code, AppLanguage.Text), failure.Error.Code);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!_windowLifetime.IsCancellationRequested)
                ShowStartupFailure(AppLanguage.Get("QuickStart.Retry"), errorCode: null);
        }
        finally
        {
            _starting = false;
            if (!_windowLifetime.IsCancellationRequested)
            {
                StartupRing.IsActive = false;
                HomeRoute.IsEnabled = ConflictRoute.IsEnabled = AdaptersRoute.IsEnabled = SettingsRoute.IsEnabled = true;
                if (RootFrame.Content is AboutPage about) about.SetHostPending(false);
                Starting.Visibility = Visibility.Collapsed;
                Shell.IsEnabled = true;
            }
        }
        return !_windowLifetime.IsCancellationRequested;
    }

    private void ShowStartupFailure(string message, string? errorCode)
    {
        _waitingForHost = ControlMessageText.CanRecoverOnHostReady(errorCode);
        _canBackUpCatalog = ControlMessageText.CanOfferCatalogBackup(errorCode);
        RecoveryBar.Title = _canBackUpCatalog ? AppLanguage.Text.LeftToRight(errorCode!) : AppLanguage.Get("Startup.Problem");
        SetRecoveryMessage(message);
        BackupCatalog.Content = AppLanguage.Get(_canBackUpCatalog ? "Startup.Backup" : "Common.Refresh");
        BackupCatalog.IsEnabled = true;
        RecoveryBar.IsOpen = true;
    }

    // Only observe the existing Host. Never replay startup or catalog operations on a timer.
    internal async Task ObserveStatusAsync(MirrorPulseAppStatusResponse status)
    {
        if (status.Error is not null || _starting || _windowLifetime.IsCancellationRequested) return;
        if (_waitingForHost)
        {
            int attempt = _startupAttempt;
            var settings = await AppControl.Client.GetSettingsAsync(_windowLifetime);
            if (attempt != _startupAttempt || _windowLifetime.IsCancellationRequested) return;
            ApplyTheme(settings.Theme);
            _waitingForHost = false;
            RecoveryBar.IsOpen = false;
        }
        if (RootFrame.Content is MainPage home) home.ObserveStatus(status);
    }

    private void SetRecoveryMessage(string message)
    {
        RecoveryBar.Message = message;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(RecoveryBar, message);
    }

    private async void RecoverStartup_Click(object sender, RoutedEventArgs args)
    {
        BackupCatalog.IsEnabled = false;
        if (!_canBackUpCatalog)
        {
            if (await StartAsync() && !RecoveryBar.IsOpen && RootFrame.Content is MainPage home)
                await home.RefreshAsync();
            return;
        }
        try
        {
            await AppControl.BackupCatalogAsync(_windowLifetime);
            if (!_windowLifetime.IsCancellationRequested)
                SetRecoveryMessage(AppLanguage.Get("Startup.BackupComplete"));
        }
        catch (OperationCanceledException) when (_windowLifetime.IsCancellationRequested) { }
        catch (MirrorPulseControlException error)
        {
            if (!_windowLifetime.IsCancellationRequested)
            {
                SetRecoveryMessage(ControlMessageText.Describe(error.Error.Code, AppLanguage.Text));
                BackupCatalog.IsEnabled = true;
            }
        }
    }

    internal async Task MonitorReleasesAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(30));
        try
        {
            do
            {
                try
                {
                    var result = await DesktopUpdatePreferences.PollAsync(_windowLifetime);
                    if (result?.Version is { } version && !_windowLifetime.IsCancellationRequested)
                    {
                        ReleaseNotice.Message = AppLanguage.Format("Release.Available", AppLanguage.Text.LeftToRight(version));
                        ReleaseLink.NavigateUri = result.ReleasePage;
                        ReleaseNotice.IsOpen = true;
                        DesktopUpdatePreferences.RecordNotice(version);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    // An inaccessible user preference must not interrupt sync or force a network request.
                }
            } while (await timer.WaitForNextTickAsync(_windowLifetime));
        }
        catch (OperationCanceledException) when (_windowLifetime.IsCancellationRequested) { }
    }

    internal void NavigateHome()
    {
        if (RootFrame.Content is null) RootFrame.Navigate(typeof(MainPage));
    }

    internal void ApplyTheme(string theme)
    {
        WindowLayout.RequestedTheme = theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        UpdateCaptionTheme();
    }

    private void UpdateCaptionTheme()
    {
        // XAML paints the extended title bar, but Windows owns its caption
        // buttons. Keep native hover, inactive and high-contrast rendering.
        AppWindow.TitleBar.PreferredTheme = WindowLayout.ActualTheme switch
        {
            ElementTheme.Light => TitleBarTheme.Light,
            ElementTheme.Dark => TitleBarTheme.Dark,
            _ => TitleBarTheme.UseDefaultAppMode
        };
    }

    private void Route_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        var item = sender.Key switch
        {
            Windows.System.VirtualKey.Number1 => HomeRoute,
            Windows.System.VirtualKey.Number2 => ConflictRoute,
            Windows.System.VirtualKey.Number3 => MarketRoute,
            Windows.System.VirtualKey.Number4 when ProductInfo.Edition.DirectAdapterId is null => AdaptersRoute,
            Windows.System.VirtualKey.Number5 => SettingsRoute,
            _ => null
        };
        if (item is null) return;
        OpenRoute(item);
        args.Handled = true;
    }

    private void OpenRoute(NavigationViewItemBase item)
    {
        if (!item.IsEnabled) return;
        Type page = item == ConflictRoute ? typeof(NotificationsPage) :
            item == MarketRoute ? typeof(MarketPage) :
            item == AdaptersRoute ? typeof(InstalledAdaptersPage) :
            item == SettingsRoute ? typeof(StartupSettingsPage) :
            item == AboutRoute ? typeof(AboutPage) : typeof(MainPage);
        if (RootFrame.CurrentSourcePageType != page) RootFrame.Navigate(page);
        if (Shell.DisplayMode != NavigationViewDisplayMode.Expanded) Shell.IsPaneOpen = false;
    }

    private void UpdateWindowLimits()
    {
        if (AppWindow.Presenter is not Microsoft.UI.Windowing.OverlappedPresenter presenter) return;
        // Presenter dimensions use physical pixels. Keep the same layout space across displays.
        double scale = WindowLayout.XamlRoot.RasterizationScale;
        int width = (int)Math.Ceiling(480 * scale);
        int height = (int)Math.Ceiling(360 * scale);
        if (presenter.PreferredMinimumWidth != width) presenter.PreferredMinimumWidth = width;
        if (presenter.PreferredMinimumHeight != height) presenter.PreferredMinimumHeight = height;
    }

    private void UpdatePane(double width)
    {
        // Keep the SplitView and its item presenters in the same mode from first layout.
        if (width <= 0) return;
        var mode = width >= Shell.ExpandedModeThresholdWidth ? NavigationViewPaneDisplayMode.Left :
            width >= Shell.CompactModeThresholdWidth ? NavigationViewPaneDisplayMode.LeftCompact :
            NavigationViewPaneDisplayMode.LeftMinimal;
        if (Shell.PaneDisplayMode == mode) return;
        Shell.PaneDisplayMode = mode;
        AppTitleBar.IsPaneToggleButtonVisible = mode != NavigationViewPaneDisplayMode.Left;
        Shell.IsPaneOpen = mode == NavigationViewPaneDisplayMode.Left;
    }

    private void Back_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = RootFrame.CanGoBack;
        GoBack();
    }

    private void GoBack()
    {
        if (RootFrame.CanGoBack) RootFrame.GoBack();
    }

    internal async Task<MirrorPulseControlOperation> RunOperationAsync(OperationStartArguments request, string title)
    {
        if (_operation.HasValue) throw new InvalidOperationException("Another operation is being observed.");
        _operation = request.OperationId;
        OperationBar.Title = title;
        OperationBar.Message = AppLanguage.Text.LeftToRight(request.OperationId.ToString("D"));
        OperationBar.Severity = InfoBarSeverity.Informational;
        OperationBar.IsClosable = false;
        OperationBar.IsOpen = true;
        CancelOperation.Visibility = Visibility.Visible;
        CancelOperation.IsEnabled = false;
        var token = _windowLifetime;
        try
        {
            var receipt = await AppControl.Client.StartOperationAsync(request, token);
            CancelOperation.IsEnabled = true;
            receipt = await AppControl.Client.WaitForOperationAsync(receipt,
                item => ShowOperationState(item.State, item.OperationId), token);
            OperationBar.Severity = receipt.State is "completed" or "resolved" ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
            ShowOperationState(receipt.State, receipt.OperationId,
                receipt.ResultReference is { } result ? AppLanguage.Text.LeftToRight(result) : null);
            return receipt;
        }
        catch
        {
            OperationBar.Severity = InfoBarSeverity.Warning;
            SetOperationMessage(AppLanguage.Format("Operation.CompletionUnconfirmed",
                AppLanguage.Text.LeftToRight(request.OperationId.ToString("D"))));
            throw;
        }
        finally
        {
            CancelOperation.Visibility = Visibility.Collapsed;
            OperationBar.IsClosable = true;
            _operation = null;
        }
    }

    private async void CancelOperation_Click(object sender, RoutedEventArgs args)
    {
        if (_operation is not { } id) return;
        CancelOperation.IsEnabled = false;
        try
        {
            var result = await AppControl.Client.CancelOperationAsync(id.ToString("D"), _windowLifetime);
            if (_operation == id)
            {
                ShowOperationState(result.State, id.ToString("D"), result.Cancellation switch
                {
                    "too-late" => AppLanguage.Get("Operation.CancelTooLate"),
                    { } code => AppLanguage.Text.LeftToRight(code),
                    _ => null,
                });
            }
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            if (_operation != id) return;
            SetOperationMessage(AppLanguage.Get("Operation.CancelUnconfirmed"));
            CancelOperation.IsEnabled = true;
        }
    }

    private void ShowOperationState(string state, string id, string? detail = null)
    {
        var text = AppLanguage.Text;
        string display = text.Format("Operation.Summary", text.LeftToRight(id), ControlMessageText.DescribeOperationState(state, text));
        if (detail is not null) display += " · " + detail;
        SetOperationMessage(display);
    }

    private void SetOperationMessage(string display)
    {
        if (OperationBar.Message == display) return;
        OperationBar.Message = display;
        LiveRegion.Announce(OperationBar);
    }

    public void NavigateToAdapterInstall(string packagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        RootFrame.Navigate(typeof(AdapterInstallPage), packagePath);
    }

    internal bool IsReviewingConflicts => RootFrame.Content is NotificationsPage;

    public void NavigateToConflict(Guid id) => RootFrame.Navigate(typeof(NotificationsPage), id.ToString("D"));

    public async Task<bool> ShowConflictNotificationAsync(MirrorPulseAppNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        var body = new TextBlock
        {
            Text = AppLanguage.Format("Notice.Body", AppLanguage.Text.LeftToRight(notification.RelativePath)),
            TextWrapping = TextWrapping.Wrap
        };
        AutomationProperties.SetAutomationId(body, "ConflictNotice." + notification.ConflictId);
        AutomationProperties.SetName(body, body.Text);
        var dialog = new ContentDialog
        {
            XamlRoot = RootFrame.XamlRoot,
            Title = AppLanguage.Get("Notice.Title"),
            Content = body,
            PrimaryButtonText = AppLanguage.Get("Notice.Open"),
            CloseButtonText = AppLanguage.Get("Notice.Later"),
            DefaultButton = ContentDialogButton.Primary,
        };
        ContentDialogResult result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            NavigateToConflict(Guid.Parse(notification.ConflictId));
            return false;
        }

        return true;
    }
}
