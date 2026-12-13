using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MirrorPulse.Control.Contracts;

namespace MirrorPulse.App;

public sealed partial class StartupSettingsPage : Page
{
    public StartupSettingsPage()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadSettingsAsync(null);
    }

    private async void StartWithWindowsToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (StartWithWindowsToggle.IsEnabled) await LoadSettingsAsync(StartWithWindowsToggle.IsOn);
    }

    private async Task LoadSettingsAsync(bool? value)
    {
        StartWithWindowsToggle.IsEnabled = false;
        try
        {
            if (value.HasValue)
                await AppControl.Client.SetSettingsAsync(new(StartWithWindows: value));
            var settings = await AppControl.Client.GetSettingsAsync();
            StartWithWindowsToggle.IsOn = settings.StartWithWindows;
            SyncRootNameText.Text = settings.SyncRootDisplayName;
            StartWithWindowsToggle.IsEnabled = true;
            StartupStatusBar.Severity = InfoBarSeverity.Informational;
            StartupStatusBar.Message = "Sign-in preference saved.";
            StartupStatusBar.IsOpen = value.HasValue && settings.StartWithWindows == value;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            StartupStatusBar.Severity = InfoBarSeverity.Warning;
            StartupStatusBar.Message = "Unable to verify the Host settings. Reopen Settings to retry.";
            StartupStatusBar.IsOpen = true;
        }
    }

    private async void Export_Click(object sender, RoutedEventArgs args)
    {
        try
        {
            var receipt = await ((App)Application.Current).CurrentWindow.RunOperationAsync(
                new(Guid.NewGuid(), MirrorPulseControlCommands.DiagnosticsCollect, IncludeLogs: Logs.IsChecked == true),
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
