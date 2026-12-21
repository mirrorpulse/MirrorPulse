using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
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
        RemovalPreviewText.Text = "Checking local files…";
        try
        {
            var settings = await AppControl.Client.SetSettingsAsync(new(PreviewRemoval: true));
            if (_suspended)
            {
                var review = settings.DetachedReview ?? throw new InvalidOperationException();
                RemovalPreviewText.Text = DetachedReviewText.Format(review);
                RegistrationAction.IsEnabled = review.ConflictCount == 0;
                return;
            }
            var preview = settings.RemovalPreview ?? throw new InvalidOperationException();
            RemovalPreviewText.Text = $"Resident {preview.Resident}, online only {preview.OnlineOnly}, partial {preview.Partial}, " +
                $"unknown {preview.Unknown}, unsynced {preview.Unsynced}. " +
                (preview.HydrationUpperBoundBytes is long bytes ? $"Up to {bytes:N0} bytes to hydrate." : "Space estimate unavailable.") +
                (preview.ReleaseHydrationUpperBoundBytes is long partial && preview.OnlineOnly > 0
                    ? $" Releasing online placeholders needs up to {partial:N0} bytes for the remaining files." : "") +
                " No files were removed.";
            if (preview is { Unsynced: 0, Unknown: 0, InventorySha256.Length: 64 })
            {
                _confirmedInventory = preview.InventorySha256;
                _onlineOnly = preview.OnlineOnly;
                RegistrationAction.IsEnabled = true;
            }
        }
        catch (Exception)
        {
            RemovalPreviewText.Text = "Could not inspect this edition’s sync folder. Check sync status and try again.";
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
            Title = remount ? "Reconnect this sync folder?" : prepareUninstall ? "Prepare this edition for uninstall?" : "Disconnect this sync folder?",
            Content = remount
                ? "Check local files and remote versions before restoring placeholders. Changed files need review. Reopen the app after verification to resume sync."
                : prepareUninstall
                    ? "Download and verify all files before disconnecting. After verification, you can uninstall this edition in Windows Settings.\n\n" +
                        RemovalPreviewText.Text
                    : "Verify every file and stop sync for this edition. Download all content, or release only online placeholders after verifying their remote copies. Local content, remote files, deployments and credentials are preserved.",
            PrimaryButtonText = remount ? "Verify and reconnect" : "Download and disconnect",
            SecondaryButtonText = !remount && !prepareUninstall && _onlineOnly > 0 ? "Release online files" : "",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        var choice = await dialog.ShowAsync();
        if (choice == ContentDialogResult.None) return;
        bool releaseOnline = !remount && choice == ContentDialogResult.Secondary;
        IsEnabled = false;
        _confirmedInventory = null;
        RegistrationAction.IsEnabled = false;
        RemovalPreviewText.Text = "Verifying files and remote versions…";
        try
        {
            var result = await AppControl.Client.SetSettingsAsync(new(Confirmed: true, RemovalDigest: remount ? null : digest,
                Remount: remount, ReleaseOnline: releaseOnline));
            if (result.UnregisteredHostProcessId is null || result.RemovalState != (remount ? null : "Disconnected"))
                throw new InvalidOperationException();
            if (prepareUninstall)
            {
                PrepareUninstall.IsEnabled = PreviewRemoval.IsEnabled = DisconnectEmpty.IsEnabled = false;
                await new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    Title = "Ready to uninstall",
                    Content = "All local files were verified and sync has stopped. You can uninstall this edition in Windows Settings.",
                    CloseButtonText = "Done",
                    DefaultButton = ContentDialogButton.Close
                }.ShowAsync();
            }
            ((App)Application.Current).CloseAfterMaintenance();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            RemovalPreviewText.Text = "Could not verify completion. Reopen Settings to check registration. Review local changes, free space and Adapter connectivity before retrying.";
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
            PreviewRemoval.Content = _suspended ? "Review local changes" : "Preview placeholder removal";
            RegistrationAction.Content = _suspended ? "Verify and reconnect" : "Disconnect…";
            RegistrationAction.IsEnabled = _suspended || _confirmedInventory is not null;
            if (_suspended)
            {
                editable = false;
                RemovalPreviewText.Text = $"Registration: {settings.RemovalState}. Sync is paused. Review your files before reconnecting.";
            }
            if (editable)
            {
                AdapterLanguage.Text = settings.Locale;
                Appearance.SelectedItem = Appearance.Items.OfType<ComboBoxItem>().Single(item => (string)item.Tag == settings.Theme);
                ((App)Application.Current).CurrentWindow.ApplyTheme(settings.Theme);
            }

            CacheSummary.Text = $"Uploads share a {settings.UploadBudgetBytes >> 30} GiB limit and leave " +
                $"{settings.MinimumFreeBytes >> 20} MiB free on disk. Temporary files are reclaimed after transfer.";
            StartWithWindowsToggle.IsOn = settings.StartWithWindows;
            SyncRootNameText.Text = settings.SyncRootDisplayName;
            StartWithWindowsToggle.IsEnabled = !_suspended && settings.StartupState is ("Enabled" or "Disabled");
            StartupStatusBar.Severity = InfoBarSeverity.Informational;
            StartupStatusBar.Message = settings.StartupState switch
            {
                "DisabledByUser" => "To allow startup again, open Windows Settings > Apps > Startup.",
                "DisabledByPolicy" => "Startup is disabled by your organization.",
                "EnabledByPolicy" => "Startup is required by your organization.",
                "Unavailable" => "Startup is only available for an installed edition.",
                _ => $"Windows sign-in task: {settings.StartupState}"
            };
            if (startupWriteFailed && settings.StartWithWindows != value)
            {
                StartupStatusBar.Severity = InfoBarSeverity.Warning;
                StartupStatusBar.Message = "Startup was not changed. " + StartupStatusBar.Message;
            }
            StartupStatusBar.IsOpen = true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (value.HasValue) StartWithWindowsToggle.IsOn = !value.Value;
            StartupStatusBar.Severity = InfoBarSeverity.Warning;
            StartupStatusBar.Message = apply
                ? "Could not confirm preferences. Check the language code and retry."
                : "Unable to verify the Host settings. Reopen Settings to retry.";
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
            Title = disconnect ? "Disconnect this empty sync folder?" : "Reset language and theme?",
            Content = disconnect
                ? "Turn off sign-in startup first. The folder must be empty with no deployments or pending work. This edition will close. Reopen it to restore registration. Installed packages and settings stay on this PC."
                : "Restore English Adapter resources and the system theme. Sign-in startup, files, deployments and credentials will stay unchanged.",
            PrimaryButtonText = disconnect ? "Disconnect" : "Reset",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        IsEnabled = false;
        try
        {
            var result = await AppControl.Client.SetSettingsAsync(new(ResetPreferences: !disconnect,
                UnregisterEmptyRoot: disconnect, Confirmed: true));
            if (disconnect && result.UnregisteredHostProcessId.HasValue)
                ((App)Application.Current).CloseAfterMaintenance();
            else
                await LoadSettingsAsync(null);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            StartupStatusBar.Severity = InfoBarSeverity.Warning;
            StartupStatusBar.Message = disconnect
                ? "Disconnect was not confirmed. Check sign-in startup, pending work and the contents of this edition’s folder."
                : "Could not confirm the reset. Reopen Settings to check the current preferences.";
            StartupStatusBar.IsOpen = true;
        }
        finally { IsEnabled = true; }
    }

    private Guid _nextExport = Guid.NewGuid();

    private async void Preview_Click(object sender, RoutedEventArgs args)
    {
        Guid id = _nextExport;
        bool logs = Logs.IsChecked == true;
        try
        {
            var preview = await AppControl.Client.PreviewDiagnosticsAsync(new(id, logs));
            if (id == _nextExport && logs == (Logs.IsChecked == true))
                ExportResult.Text = $"{preview.Description} {preview.PackagePath}";
        }
        catch (Exception)
        {
            if (id == _nextExport) ExportResult.Text = "Could not preview the diagnostic package.";
        }
    }

    private async void Export_Click(object sender, RoutedEventArgs args)
    {
        try
        {
            Guid id = _nextExport;
            _nextExport = Guid.NewGuid();
            var receipt = await ((App)Application.Current).CurrentWindow.RunOperationAsync(
                new(id, MirrorPulseControlCommands.DiagnosticsCollect, IncludeLogs: Logs.IsChecked == true),
                "Exporting diagnostics");
            ExportResult.Text = receipt.ResultReference ?? receipt.State;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(ExportResult,
                $"ExportResult.{receipt.State}.{receipt.OperationId}");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            ExportResult.Text = "The export could not be confirmed.";
        }
    }
}
