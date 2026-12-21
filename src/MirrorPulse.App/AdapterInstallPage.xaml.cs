using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.Storage.Pickers;
using MirrorPulse.Control.Client;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Core;

namespace MirrorPulse.App;

/// <summary>
/// Provides the user flow for installing a packaged Adapter.
/// </summary>
public sealed partial class AdapterInstallPage : Page
{
    public AdapterInstallPage()
    {
        InitializeComponent();
        EditionNotice.Text = AppLanguage.Format("Install.ScopedChoose", ProductInfo.Name);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string packagePath &&
            string.Equals(Path.GetExtension(packagePath), ".mpadapter", StringComparison.OrdinalIgnoreCase))
        {
            PackagePathTextBox.Text = packagePath;
        }
    }

    private async void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker(((App)Application.Current).CurrentWindow.AppWindow.Id)
            {
                FileTypeFilter = { ".mpadapter" },
                CommitButtonText = AppLanguage.Get("Install.Select"),
            };
            PickFileResult? result = await picker.PickSingleFileAsync();
            if (result is not null)
            {
                PackagePathTextBox.Text = result.Path;
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            InstallStatusBar.Severity = InfoBarSeverity.Error;
            InstallStatusBar.Message = AppLanguage.Get("Install.PickerFailed");
            InstallStatusBar.IsOpen = true;
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) =>
        Frame.Navigate(ProductInfo.Edition.DirectAdapterId is null ? typeof(InstalledAdaptersPage) : typeof(MainPage));

    private async void InstallButton_Click(object sender, RoutedEventArgs e)
    {
        InstallStatusBar.IsOpen = true;
        if (string.IsNullOrWhiteSpace(PackagePathTextBox.Text))
        {
            InstallStatusBar.Message = AppLanguage.Get("Install.Choose");
            return;
        }

        InstallButton.IsEnabled = BrowseButton.IsEnabled = Dismiss.IsEnabled = PackagePathTextBox.IsEnabled = false;
        InstallStatusBar.IsOpen = false;
        InstallResult.Text = "";
        AutomationProperties.SetAutomationId(InstallResult, "Installing");
        try
        {
            var result = await ((App)Application.Current).CurrentWindow.RunOperationAsync(
                new(Guid.NewGuid(), MirrorPulseControlCommands.AdapterInstall, Path.GetFullPath(PackagePathTextBox.Text.Trim())),
                AppLanguage.Get("Install.Progress"));
            if (!ReferenceEquals(Frame?.Content, this)) return;
            if (result.State != "completed")
            {
                InstallResult.Text = AppLanguage.Get(result.State == "cancelled" ? "Install.Cancelled" : "Install.CheckSignature");
                AutomationProperties.SetAutomationId(InstallResult, $"InstallResult.{result.State}");
                return;
            }
            if (string.IsNullOrWhiteSpace(result.ResultReference))
            {
                throw new InvalidDataException("The Host did not return the new installation ID.");
            }
            Frame.Navigate(typeof(InstanceConfigurationPage), result.ResultReference);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            InstallStatusBar.Severity = InfoBarSeverity.Error;
            InstallStatusBar.Message = error is MirrorPulseControlException control
                ? ControlMessageText.Describe(control.Error.Code, AppLanguage.Text) : AppLanguage.Get("Install.Failed");
            InstallStatusBar.IsOpen = true;
        }
        finally
        {
            InstallButton.IsEnabled = BrowseButton.IsEnabled = Dismiss.IsEnabled = PackagePathTextBox.IsEnabled = true;
        }
    }
}
