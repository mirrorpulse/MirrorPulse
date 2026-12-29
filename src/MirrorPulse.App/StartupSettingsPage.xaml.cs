using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using MirrorPulse.Control.Client;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Core.Localization;

namespace MirrorPulse.App;

public sealed partial class StartupSettingsPage : Page
{
    private string? _confirmedInventory;
    private long _onlineOnly;
    private bool _suspended;
    private bool _loadedLanguages;

    public StartupSettingsPage()
    {
        InitializeComponent();
        OptionalContent.Track(StartupStatusBar, ExportResult, RemovalPreviewText);
        var systemLanguage = new ComboBoxItem { Content = AppLanguage.Get("Settings.SystemLanguage") };
        AutomationProperties.SetAutomationId(systemLanguage, "DisplayLanguage.System");
        DisplayLanguage.Items.Add(systemLanguage);
        string? selectedLanguage = AppLanguage.Preference;
        foreach (var language in ProductText.Languages)
        {
            var culture = System.Globalization.CultureInfo.GetCultureInfo(language.Value);
            var option = new ComboBoxItem
            {
                Content = culture.NativeName,
                Tag = language.Value,
                FlowDirection = culture.TextInfo.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight
            };
            AutomationProperties.SetAutomationId(option, "DisplayLanguage." + language.Value);
            DisplayLanguage.Items.Add(option);
            if (selectedLanguage == language.Value) DisplayLanguage.SelectedItem = option;
        }
        if (DisplayLanguage.SelectedIndex == -1) DisplayLanguage.SelectedIndex = 0;
        _loadedLanguages = true;
        Loaded += async (_, _) => await LoadSettingsAsync(null);
    }

    private async void StartWithWindowsToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (StartWithWindowsToggle.IsEnabled) await LoadSettingsAsync(StartWithWindowsToggle.IsOn);
    }

    private async void PreviewRemoval_Click(object sender, RoutedEventArgs args) => await PreviewRemovalAsync();

    private async Task PreviewRemovalAsync()
    {
        IsEnabled = false;
        _confirmedInventory = null;
        RegistrationAction.IsEnabled = false;
        RemovalPreviewText.Text = AppLanguage.Get("Maintenance.CheckFiles");
        try
        {
            var settings = await AppControl.Client.SetSettingsAsync(new(PreviewRemoval: true));
            if (_suspended)
            {
                var review = settings.DetachedReview ?? throw new InvalidOperationException();
                RemovalPreviewText.Text = DetachedReviewText.Format(review, AppLanguage.Text);
                RegistrationAction.IsEnabled = review.ConflictCount == 0;
                return;
            }
            var preview = settings.RemovalPreview ?? throw new InvalidOperationException();
            RemovalPreviewText.Text = AppLanguage.Format("Maintenance.Inventory", preview.Resident, preview.OnlineOnly, preview.Partial,
                preview.Unknown, preview.Unsynced) + " " +
                (preview.HydrationUpperBoundBytes is long bytes ? AppLanguage.Format("Maintenance.Space", bytes) :
                    AppLanguage.Get("Maintenance.SpaceUnknown")) +
                (preview.ReleaseHydrationUpperBoundBytes is long partial && preview.OnlineOnly > 0
                    ? " " + AppLanguage.Format("Maintenance.ReleaseSpace", partial) : "") +
                " " + AppLanguage.Get("Maintenance.NothingRemoved");
            if (preview is { Unsynced: 0, Unknown: 0, InventorySha256.Length: 64 })
            {
                _confirmedInventory = preview.InventorySha256;
                _onlineOnly = preview.OnlineOnly;
                RegistrationAction.IsEnabled = true;
            }
        }
        catch (Exception)
        {
            RemovalPreviewText.Text = AppLanguage.Get("Maintenance.CannotInspect");
        }
        finally { IsEnabled = true; }
    }

    private async void RegistrationAction_Click(object sender, RoutedEventArgs args) => await ChangeRegistrationAsync(prepareUninstall: false);

    private async void PrepareUninstall_Click(object sender, RoutedEventArgs args)
    {
        if (_suspended) return;
        await PreviewRemovalAsync();
        if (_confirmedInventory is not null) await ChangeRegistrationAsync(prepareUninstall: true);
    }

    private async Task ChangeRegistrationAsync(bool prepareUninstall)
    {
        bool remount = _suspended;
        string? digest = _confirmedInventory;
        if (!remount && digest is null) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = AppLanguage.Get(remount ? "Maintenance.ReconnectTitle" :
                prepareUninstall ? "Maintenance.PrepareTitle" : "Maintenance.DisconnectTitle"),
            Content = remount
                ? AppLanguage.Get("Maintenance.ReconnectHelp")
                : prepareUninstall
                    ? AppLanguage.Get("Maintenance.PrepareHelp") + "\n\n" +
                        RemovalPreviewText.Text
                    : AppLanguage.Get("Maintenance.DisconnectHelp"),
            PrimaryButtonText = AppLanguage.Get(remount ? "Maintenance.Reconnect" : "Maintenance.DownloadDisconnect"),
            SecondaryButtonText = !remount && !prepareUninstall && _onlineOnly > 0 ? AppLanguage.Get("Maintenance.Release") : "",
            CloseButtonText = AppLanguage.Get("Common.Cancel"),
            DefaultButton = ContentDialogButton.Close
        };
        var choice = await dialog.ShowAsync();
        if (choice == ContentDialogResult.None) return;
        bool releaseOnline = !remount && choice == ContentDialogResult.Secondary;
        IsEnabled = false;
        _confirmedInventory = null;
        RegistrationAction.IsEnabled = false;
        RemovalPreviewText.Text = AppLanguage.Get("Maintenance.VerifyFiles");
        try
        {
            var result = await AppControl.Client.SetSettingsAsync(new(Confirmed: true, RemovalDigest: remount ? null : digest,
                Remount: remount, ReleaseOnline: releaseOnline));
            if (result.UnregisteredHostProcessId is not int stoppedHost || result.RemovalState != (remount ? null : "Disconnected"))
                throw new InvalidOperationException();
            await MirrorPulseHostExit.WaitAsync(stoppedHost, TimeSpan.FromSeconds(45), CancellationToken.None);
            if (prepareUninstall)
            {
                PrepareUninstall.IsEnabled = PreviewRemoval.IsEnabled = DisconnectEmpty.IsEnabled = false;
                await new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    Title = AppLanguage.Get("Maintenance.ReadyUninstall"),
                    Content = AppLanguage.Get("Maintenance.UninstallHelp"),
                    CloseButtonText = AppLanguage.Get("QuickStart.Done"),
                    DefaultButton = ContentDialogButton.Close
                }.ShowAsync();
            }
            ((App)Application.Current).CloseAfterMaintenance();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            RemovalPreviewText.Text = AppLanguage.Get("Maintenance.NotConfirmed");
        }
        finally { IsEnabled = true; }
    }

    private void Sync_Click(object sender, RoutedEventArgs args) => Frame.Navigate(typeof(SyncStatusPage));

    private void Trust_Click(object sender, RoutedEventArgs args) => Frame.Navigate(typeof(DeveloperModePage));

    private void Install_Click(object sender, RoutedEventArgs args) => Frame.Navigate(typeof(AdapterInstallPage));

    private void QuickStart_Click(object sender, RoutedEventArgs args) => Frame.Navigate(typeof(QuickStartPage));

    private void DisplayLanguage_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (!_loadedLanguages || DisplayLanguage.SelectedItem is not ComboBoxItem choice) return;
        try
        {
            string? explicitCulture = choice.Tag as string;
            AppLanguage.SetPreference(explicitCulture);
            DisplayLanguageNotice.Text = AppLanguage.Get("Settings.LanguageRestart");
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            DisplayLanguageNotice.Text = AppLanguage.Get("Settings.LanguageFailed");
        }
        DisplayLanguageNotice.Visibility = Visibility.Visible;
    }

    private async void Quit_Click(object sender, RoutedEventArgs args)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = AppLanguage.Get("Settings.QuitConfirm"),
            Content = AppLanguage.Get("Settings.QuitHelp"),
            PrimaryButtonText = AppLanguage.Get("Settings.Quit"),
            CloseButtonText = AppLanguage.Get("Common.Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        IsEnabled = false;
        StartupStatusBar.Message = AppLanguage.Get("Settings.QuitWait");
        StartupStatusBar.Severity = InfoBarSeverity.Informational;
        StartupStatusBar.IsOpen = true;
        try { await ((App)Application.Current).StopSyncAndExitAsync(); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            StartupStatusBar.Severity = InfoBarSeverity.Warning;
            StartupStatusBar.Message = AppLanguage.Get("Settings.QuitFailed");
        }
        finally { IsEnabled = true; }
    }

    private async void Apply_Click(object sender, RoutedEventArgs args) =>
        await LoadSettingsAsync(null, apply: true);

    private async Task LoadSettingsAsync(bool? value, bool apply = false)
    {
        SavePreferences.IsEnabled = false;
        StartWithWindowsToggle.IsEnabled = false;
        bool editable = !value.HasValue;
        AdapterLanguage.IsEnabled = Appearance.IsEnabled = false;
        try
        {
            bool startupWriteFailed = false;
            if (value.HasValue)
            {
                try
                {
                    await AppControl.Client.SetSettingsAsync(new(StartWithWindows: value));
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    // Windows policy can change while the page is open. Read back without retrying the write.
                    startupWriteFailed = true;
                }
            }
            if (apply && Appearance.SelectedItem is ComboBoxItem { Tag: string theme })
                await AppControl.Client.SetSettingsAsync(new(Locale: AdapterLanguage.Text, Theme: theme));
            var settings = await AppControl.Client.GetSettingsAsync();
            _suspended = settings.RemovalState is not null;
            DisconnectEmpty.IsEnabled = !_suspended;
            PrepareUninstall.IsEnabled = !_suspended;
            PreviewRemoval.IsEnabled = !_suspended || settings.RemovalState == "Disconnected";
            PreviewRemoval.Content = AppLanguage.Get(_suspended ? "Maintenance.Review" : "Settings.InspectRemoval");
            RegistrationAction.Content = AppLanguage.Get(_suspended ? "Maintenance.Reconnect" : "Settings.Disconnect");
            RegistrationAction.IsEnabled = _suspended || _confirmedInventory is not null;
            if (settings.RemovalState is { } removalState)
            {
                editable = false;
                RemovalPreviewText.Text = $"{AppLanguage.Get("Maintenance.Detached")} ({AppLanguage.Text.LeftToRight(removalState)})";
            }
            if (editable)
            {
                AdapterLanguage.Text = settings.Locale;
                Appearance.SelectedItem = Appearance.Items.OfType<ComboBoxItem>().Single(item => (string)item.Tag == settings.Theme);
                ((App)Application.Current).CurrentWindow.ApplyTheme(settings.Theme);
            }

            CacheSummary.Text = AppLanguage.Format("Settings.CacheLimits", settings.UploadBudgetBytes >> 30, settings.MinimumFreeBytes >> 20);
            StartWithWindowsToggle.IsOn = settings.StartWithWindows;
            SyncRootNameText.Text = settings.SyncRootDisplayName;
            StartWithWindowsToggle.IsEnabled = !_suspended && settings.StartupState is ("Enabled" or "Disabled");
            StartupStatusBar.Severity = InfoBarSeverity.Informational;
            StartupStatusBar.Message = AppLanguage.Text.Strings.TryGetValue("Settings.SignIn." + settings.StartupState, out var signIn)
                ? signIn : AppLanguage.Format("Settings.SignInUnknown", AppLanguage.Text.LeftToRight(settings.StartupState));
            if (startupWriteFailed && settings.StartWithWindows != value)
            {
                StartupStatusBar.Severity = InfoBarSeverity.Warning;
                StartupStatusBar.Message = AppLanguage.Get("Settings.SignInUnchanged") + " " + StartupStatusBar.Message;
            }
            if (apply && settings.StartupState is ("Enabled" or "Disabled"))
                StartupStatusBar.Message = AppLanguage.Get("Settings.Saved");
            StartupStatusBar.IsOpen = apply || value.HasValue || settings.StartupState is not ("Enabled" or "Disabled");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (value.HasValue) StartWithWindowsToggle.IsOn = !value.Value;
            StartupStatusBar.Severity = InfoBarSeverity.Warning;
            StartupStatusBar.Message = AppLanguage.Get(apply ? "Settings.SaveFailed" : "Settings.HostFailed");
            StartupStatusBar.IsOpen = true;
        }
        finally
        {
            AdapterLanguage.IsEnabled = Appearance.IsEnabled = true;
            SavePreferences.IsEnabled = Appearance.SelectedItem is not null;
        }
    }

    private async void Reset_Click(object sender, RoutedEventArgs args) => await MaintainAsync(false);

    private async void Disconnect_Click(object sender, RoutedEventArgs args) => await MaintainAsync(true);

    private async Task MaintainAsync(bool disconnect)
    {
        if (!IsEnabled) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = AppLanguage.Get(disconnect ? "Maintenance.EmptyTitle" : "Maintenance.ResetTitle"),
            Content = AppLanguage.Get(disconnect ? "Maintenance.EmptyHelp" : "Maintenance.ResetHelp"),
            PrimaryButtonText = AppLanguage.Get(disconnect ? "Maintenance.EmptyAction" : "Maintenance.ResetAction"),
            CloseButtonText = AppLanguage.Get("Common.Cancel"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        IsEnabled = false;
        try
        {
            var result = await AppControl.Client.SetSettingsAsync(new(ResetPreferences: !disconnect,
                UnregisterEmptyRoot: disconnect, Confirmed: true));
            if (disconnect)
            {
                if (result.UnregisteredHostProcessId is not int stoppedHost) throw new InvalidOperationException();
                await MirrorPulseHostExit.WaitAsync(stoppedHost, TimeSpan.FromSeconds(45), CancellationToken.None);
                ((App)Application.Current).CloseAfterMaintenance();
            }
            else
                await LoadSettingsAsync(null);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            StartupStatusBar.Severity = InfoBarSeverity.Warning;
            StartupStatusBar.Message = AppLanguage.Get(disconnect ? "Maintenance.EmptyFailed" : "Maintenance.ResetFailed");
            StartupStatusBar.IsOpen = true;
        }
        finally { IsEnabled = true; }
    }

    private Guid _nextExport = Guid.NewGuid();

    private async void Preview_Click(object sender, RoutedEventArgs args)
    {
        if (!ExportDiagnostics.IsEnabled) return;
        Guid id = _nextExport;
        bool logs = Logs.IsChecked == true;
        ShowExportPath(null);
        AutomationProperties.SetAutomationId(ExportResult, "DiagnosticsExportPreview");
        try
        {
            var preview = await AppControl.Client.PreviewDiagnosticsAsync(new(id, logs));
            if (id == _nextExport && logs == (Logs.IsChecked == true))
            {
                if (preview.OperationId != id || preview.IncludeLogs != logs) throw new InvalidOperationException();
                ExportResult.Text = AppLanguage.Get(logs ? "Settings.DiagnosticsWithLogs" : "Settings.DiagnosticsNoLogs");
                ShowExportPath(preview.PackagePath);
            }
        }
        catch (Exception)
        {
            if (id == _nextExport) ExportResult.Text = AppLanguage.Get("Settings.DiagnosticsPreviewFailed");
        }
    }

    private async void Export_Click(object sender, RoutedEventArgs args)
    {
        ExportDiagnostics.IsEnabled = false;
        ShowExportPath(null);
        AutomationProperties.SetAutomationId(ExportResult, "DiagnosticsExportPending");
        try
        {
            Guid id = _nextExport;
            _nextExport = Guid.NewGuid();
            var receipt = await ((App)Application.Current).CurrentWindow.RunOperationAsync(
                new(id, MirrorPulseControlCommands.DiagnosticsCollect, IncludeLogs: Logs.IsChecked == true),
                AppLanguage.Get("Settings.Exporting"));
            bool published = receipt.State == "completed";
            if (published && string.IsNullOrWhiteSpace(receipt.ResultReference)) throw new InvalidDataException();
            ExportResult.Text = published ? AppLanguage.Get("Settings.Exported") :
                AppLanguage.Format("Settings.ExportState", AppLanguage.Text.LeftToRight(receipt.State));
            if (published) ShowExportPath(receipt.ResultReference);
            AutomationProperties.SetAutomationId(ExportResult,
                $"ExportResult.{receipt.State}.{receipt.OperationId}");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            ExportResult.Text = AppLanguage.Get("Settings.ExportFailed");
            AutomationProperties.SetAutomationId(ExportResult, "DiagnosticsExportFailed");
        }
        finally { ExportDiagnostics.IsEnabled = true; }
    }

    private void ShowExportPath(string? path)
    {
        ExportPath.Text = path ?? string.Empty;
        ExportPath.Visibility = string.IsNullOrEmpty(path) ? Visibility.Collapsed : Visibility.Visible;
    }
}
