using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.Storage.Pickers;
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
        EditionNotice.Text = $"Install a signed package in {ProductInfo.Name}. Other editions will stay unchanged.";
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
                CommitButtonText = "Select Adapter package",
            };
            PickFileResult? result = await picker.PickSingleFileAsync();
            if (result is not null)
            {
                PackagePathTextBox.Text = result.Path;
            }
        }
        catch (Exception exception)
        {
            InstallStatusBar.Severity = InfoBarSeverity.Error;
            InstallStatusBar.Message = $"Could not open the file picker: {exception.Message}";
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
            InstallStatusBar.Message = "Choose a .mpadapter package first.";
            return;
        }

        InstallButton.IsEnabled = BrowseButton.IsEnabled = Dismiss.IsEnabled = PackagePathTextBox.IsEnabled = false;
        InstallStatusBar.IsOpen = false;
        InstallResult.Text = "";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(InstallResult, "Installing");
        try
        {
            var result = await ((App)Application.Current).CurrentWindow.RunOperationAsync(
                new(Guid.NewGuid(), MirrorPulseControlCommands.AdapterInstall, Path.GetFullPath(PackagePathTextBox.Text.Trim())),
                "Installing Adapter");
            if (!ReferenceEquals(Frame?.Content, this)) return;
            if (result.State != "completed")
            {
                InstallResult.Text = result.State == "cancelled"
                    ? "Installation cancelled."
                    : "Package not installed. Check the package and its publisher signature.";
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(InstallResult, $"InstallResult.{result.State}");
                return;
            }
            if (string.IsNullOrWhiteSpace(result.ResultReference))
            {
                throw new InvalidDataException("The Host did not return the new installation ID.");
            }
            InstallStatusBar.Severity = InfoBarSeverity.Success;
            InstallStatusBar.Message = "The signed Adapter is installed. Configure its first instance.";
            Frame.Navigate(typeof(InstanceConfigurationPage), result.ResultReference);
        }
        catch (Exception exception)
        {
            InstallStatusBar.Severity = InfoBarSeverity.Error;
            InstallStatusBar.Message = $"Could not install the Adapter: {exception.Message}";
        }
        finally
        {
            InstallButton.IsEnabled = BrowseButton.IsEnabled = Dismiss.IsEnabled = PackagePathTextBox.IsEnabled = true;
        }
    }
}
