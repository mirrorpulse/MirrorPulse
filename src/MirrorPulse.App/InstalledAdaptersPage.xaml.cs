using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;

namespace MirrorPulse.App;

/// <summary>
/// Lists installed Adapter packages and their configured instances.
/// </summary>
public sealed partial class InstalledAdaptersPage : Page
{
    private MirrorPulseControlTopology _topology = new([], [], [], []);
    private MirrorPulseControlInstance[] _instances = [];
    private MirrorPulseControlInstallation[] _versions = [];
    private bool _loading;
    private bool _checkingUpdate;

    public InstalledAdaptersPage()
    {
        InitializeComponent();
        Loaded += InstalledAdaptersPage_Loaded;
    }

    private async void InstalledAdaptersPage_Loaded(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync(string? selectedInstanceId = null)
    {
        try
        {
            MirrorPulseControlTopology topology = await AppControl.Client.GetAdapterTopologyAsync();
            _loading = true;
            _topology = topology;
            _instances = topology.Instances.ToArray();
            InstalledAdaptersList.ItemsSource = topology.Installations.Select(installation =>
            {
                string instances = string.Join(", ", topology.Instances
                    .Where(instance => instance.InstallId == installation.InstallId)
                    .Select(instance => instance.DisplayName));
                return $"{installation.AdapterId}  ·  {installation.Version}  ·  {installation.InstallId}" +
                    (instances.Length == 0 ? string.Empty : $"  ·  {instances}");
            }).ToArray();
            EmptyStateText.Visibility = topology.Installations.Count == 0
                ? Visibility.Visible : Visibility.Collapsed;
            InstanceSelector.ItemsSource = _instances.Select(instance =>
                $"{instance.DisplayName}  ·  {instance.InstanceId}" +
                (instance.HealthIssues?.Any(issue => issue.RequiresConfiguration) == true ? "  ·  Needs configuration" : string.Empty)).ToArray();
            int index = selectedInstanceId is null ? 0 :
                Array.FindIndex(_instances, instance => instance.InstanceId == selectedInstanceId);
            InstanceSelector.SelectedIndex = _instances.Length == 0 ? -1 : Math.Max(0, index);
            UpdateInstanceSelection();
            _loading = false;
        }
        catch (Exception exception)
        {
            _loading = false;
            EmptyStateText.Text = $"Could not read installed Adapters: {exception.Message}";
            EmptyStateText.Visibility = Visibility.Visible;
        }
    }

    private void InstanceSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading)
        {
            UpdateInstanceSelection();
        }
    }

    private void UpdateInstanceSelection()
    {
        bool wasLoading = _loading;
        _loading = true;
        try
        {
            ApplyInstanceSelection();
        }
        finally
        {
            _loading = wasLoading;
        }
    }

    private void ApplyInstanceSelection()
    {
        int index = InstanceSelector.SelectedIndex;
        RetryWorkerButton.Visibility = Visibility.Collapsed;
        CheckUpdateButton.IsEnabled = !_checkingUpdate && index >= 0 && index < _instances.Length;
        if (index < 0 || index >= _instances.Length)
        {
            _versions = [];
            VersionSelector.ItemsSource = Array.Empty<string>();
            UseVersionButton.IsEnabled = false;
            AdapterEnableToggle.IsEnabled = false;
            ConfigureInstanceButton.IsEnabled = false;
            AdapterHealthNotice.IsOpen = false;
            return;
        }

        MirrorPulseControlInstance instance = _instances[index];
        if (instance.Deployment?.EffectiveState is MirrorPulseDeploymentEffectiveState.Quarantined or MirrorPulseDeploymentEffectiveState.Failed)
            RetryWorkerButton.Visibility = Visibility.Visible;
        ConfigureInstanceButton.IsEnabled = instance.ConfigurationRevision is not null;
        AdapterHealthNotice.Title = instance.HealthIssues?.Any(issue => issue.RequiresConfiguration) == true
            ? "Configuration needs attention" : "Adapter health";
        AdapterHealthNotice.Message = string.Join(Environment.NewLine, (instance.HealthIssues ?? []).Select(AdapterHealthText.Describe));
        AdapterHealthNotice.IsOpen = instance.HealthIssues is { Count: > 0 };
        _versions = _topology.Installations.Where(installation => installation.AdapterId == instance.AdapterId)
            .OrderBy(installation => installation.Version, StringComparer.Ordinal)
            .ToArray();
        VersionSelector.ItemsSource = _versions.Select(installation =>
            $"{installation.Version}  ·  {installation.InstallId}").ToArray();
        VersionSelector.SelectedIndex = Array.FindIndex(_versions, installation =>
            installation.InstallId == instance.InstallId);
        AdapterEnableToggle.IsEnabled = true;
        AdapterEnableToggle.IsOn = instance.Enabled;
        UpdateVersionButton();
    }

    private async void CheckUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        int index = InstanceSelector.SelectedIndex;
        if (_checkingUpdate || index < 0 || index >= _instances.Length) return;

        MirrorPulseControlInstance instance = _instances[index];
        _checkingUpdate = true;
        CheckUpdateButton.IsEnabled = false;
        ActionStatusText.Text = "Checking for an Adapter update…";
        try
        {
            AdapterUpdateCheck check = await AppControl.Client.CheckInstanceUpdateAsync(instance.InstanceId);
            if (check.OfferId is not { } offerId)
            {
                ActionStatusText.Text = check.Availability switch
                {
                    AdapterUpdateAvailability.AlreadyInstalled => $"Version {check.AvailableVersion} is already installed. Select it to use it for this instance.",
                    AdapterUpdateAvailability.Current => $"Version {check.CurrentVersion} is current.",
                    AdapterUpdateAvailability.Offline => "Start the Adapter instance before checking for updates.",
                    _ => "This Adapter does not offer update checks.",
                };
                return;
            }

            if (XamlRoot is not { } root || InstanceSelector.SelectedIndex != index ||
                index >= _instances.Length || _instances[index].InstanceId != instance.InstanceId)
            {
                ActionStatusText.Text = "Select the instance and check for updates again.";
                return;
            }

            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = $"Install Adapter version {check.AvailableVersion}?",
                Content = new TextBlock
                {
                    Text = $"Source: {check.Source}{Environment.NewLine}After installation, select the version to use it for this instance.",
                    TextWrapping = TextWrapping.Wrap,
                },
                PrimaryButtonText = "Install version",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
            };
            ActionStatusText.Text = string.Empty;
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            AdapterUpdateInstallation installed = await AppControl.Client.InstallInstanceUpdateAsync(offerId);
            await RefreshAsync(instance.InstanceId);
            ActionStatusText.Text = $"Installed version {installed.Version}. Select it to use it for this instance.";
        }
        catch (Exception exception)
        {
            ActionStatusText.Text = exception.Message;
        }
        finally
        {
            _checkingUpdate = false;
            CheckUpdateButton.IsEnabled = InstanceSelector.SelectedIndex >= 0;
        }
    }

    private void VersionSelector_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        UpdateVersionButton();

    private void UpdateVersionButton()
    {
        int instanceIndex = InstanceSelector.SelectedIndex;
        int versionIndex = VersionSelector.SelectedIndex;
        UseVersionButton.IsEnabled = instanceIndex >= 0 && instanceIndex < _instances.Length &&
            versionIndex >= 0 && versionIndex < _versions.Length &&
            _versions[versionIndex].InstallId != _instances[instanceIndex].InstallId;
    }

    private async void UseVersionButton_Click(object sender, RoutedEventArgs e)
    {
        int instanceIndex = InstanceSelector.SelectedIndex;
        int versionIndex = VersionSelector.SelectedIndex;
        if (instanceIndex < 0 || instanceIndex >= _instances.Length ||
            versionIndex < 0 || versionIndex >= _versions.Length)
        {
            return;
        }

        string instanceId = _instances[instanceIndex].InstanceId;
        try
        {
            await AppControl.Client.SelectInstallationAsync(instanceId,
                _versions[versionIndex].InstallId);
            ActionStatusText.Text = "The instance version selection was saved. Restart MirrorPulse to run this version.";
            await RefreshAsync(instanceId);
        }
        catch (Exception exception)
        {
            ActionStatusText.Text = $"Could not select the Adapter version: {exception.Message}";
        }
    }

    private async void RetryWorkerButton_Click(object sender, RoutedEventArgs e)
    {
        if (InstanceSelector.SelectedIndex < 0 || InstanceSelector.SelectedIndex >= _instances.Length) return;
        string id = _instances[InstanceSelector.SelectedIndex].InstanceId;
        RetryWorkerButton.IsEnabled = false;
        try
        {
            await AppControl.Client.RetryInstanceAsync(id);
            ActionStatusText.Text = "Worker retry requested.";
            await RefreshAsync(id);
        }
        catch (Exception error) { ActionStatusText.Text = error.Message; }
        finally { RetryWorkerButton.IsEnabled = true; }
    }

    private async void AdapterEnableToggle_Toggled(object sender, RoutedEventArgs e)
    {
        int index = InstanceSelector.SelectedIndex;
        if (_loading || index < 0 || index >= _instances.Length)
        {
            return;
        }

        string instanceId = _instances[index].InstanceId;
        try
        {
            AdapterEnableToggle.IsEnabled = false;
            bool enabled = AdapterEnableToggle.IsOn;
            await AppControl.Client.SetInstanceEnabledAsync(instanceId, enabled);
            ActionStatusText.Text = enabled ? "Synchronization enabled." : "Synchronization paused. Local files are retained.";
            await RefreshAsync(instanceId);
        }
        catch (Exception exception)
        {
            ActionStatusText.Text = $"Could not change synchronization: {exception.Message}";
            await RefreshAsync(instanceId);
        }
    }

    private void SyncStatusButton_Click(object sender, RoutedEventArgs e) =>
        Frame.Navigate(typeof(SyncStatusPage));

    private void InstallAdapterButton_Click(object sender, RoutedEventArgs e) =>
        Frame.Navigate(typeof(AdapterInstallPage));

    private void ConfigureInstanceButton_Click(object sender, RoutedEventArgs e)
    {
        int index = InstanceSelector.SelectedIndex;
        if (index >= 0 && index < _instances.Length && _instances[index].ConfigurationRevision is not null)
            Frame.Navigate(typeof(InstanceConfigurationPage), InstanceId.Parse(_instances[index].InstanceId));
    }

    private void CreateInstanceButton_Click(object sender, RoutedEventArgs e)
    {
        int index = InstalledAdaptersList.SelectedIndex;
        if (index < 0 || index >= _topology.Installations.Count)
        {
            ActionStatusText.Text = "Select an installed Adapter first.";
            return;
        }

        Frame.Navigate(typeof(InstanceConfigurationPage), _topology.Installations[index].InstallId);
    }
}
