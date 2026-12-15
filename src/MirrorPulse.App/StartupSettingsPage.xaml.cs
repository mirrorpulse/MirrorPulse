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
            StartWithWindowsToggle.IsEnabled = settings.StartupState is "Enabled" or "Disabled";
            StartupStatusBar.Severity = InfoBarSeverity.Informational;
            StartupStatusBar.Message = settings.StartupState switch
            {
                "DisabledByUser" => "To allow startup again, open Windows Settings > Apps > Startup.",
                "DisabledByPolicy" => "Startup is disabled by your organization.",
                "EnabledByPolicy" => "Startup is required by your organization.",
                "Unavailable" => "Startup is only available for an installed edition.",
                _ => $"Windows sign-in task: {settings.StartupState}"
            };
            StartupStatusBar.IsOpen = true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            StartupStatusBar.Severity = InfoBarSeverity.Warning;
            StartupStatusBar.Message = "Unable to verify the Host settings. Reopen Settings to retry.";
            StartupStatusBar.IsOpen = true;
        }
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
