using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using MirrorPulse.Control.Client;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;

namespace MirrorPulse.App;

public sealed partial class InstalledAdaptersPage : Page
{
    private MirrorPulseControlTopology? _topology;
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    private bool _busy;

    public InstalledAdaptersPage()
    {
        InitializeComponent();
        Loaded += async (_, _) => await RunAsync();
    }

    private void SearchChanged(object sender, TextChangedEventArgs e) => Render();
    private void SortChanged(object sender, SelectionChangedEventArgs e) => Render();
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RunAsync();

    private async Task RunAsync(Func<Task<string?>>? action = null)
    {
        if (_busy) return;
        _busy = true;
        IsEnabled = false;
        Notice.IsOpen = false;
        try
        {
            if (action is not null && await action() is { } message)
                ShowNotice(message, InfoBarSeverity.Informational);
            _topology = await AppControl.Client.GetAdapterTopologyAsync();
        }
        catch (Exception error)
        {
            ShowNotice(error.Message, InfoBarSeverity.Error);
        }
        finally
        {
            _busy = false;
            IsEnabled = true;
            Render();
        }
    }

    private void ShowNotice(string message, InfoBarSeverity severity)
    {
        Notice.Message = message;
        Notice.Severity = severity;
        Notice.IsOpen = true;
    }

    private void Render()
    {
        if (_topology is null || _busy) return;
        var groups = AdapterDeploymentGroup.Read(_topology, Search.Text, (AdapterGroupSort)Sort.SelectedIndex);
        InstalledAdaptersList.Children.Clear();
        EmptyStateText.Visibility = groups.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyStateText.Text = _topology.Installations.Count == 0
            ? "No Adapters are installed yet." : "No matches. Try another name, version or folder.";
        foreach (var group in groups)
        {
            var content = new StackPanel { Spacing = 14 };
            var versions = VersionList(group, 0, "Version for new deployment");
            var create = ActionButton("New deployment", "AdapterInstanceCreate", () =>
                Frame.Navigate(typeof(InstanceConfigurationPage), group.Versions[versions.SelectedIndex].InstallId));
            var uninstall = ActionButton("Uninstall", "AdapterVersionUninstall", async () =>
            {
                if (versions.SelectedIndex >= 0)
                    await ConfirmUninstallAsync(group, group.Versions[versions.SelectedIndex]);
            });
            content.Children.Add(Row(versions, create, uninstall));
            foreach (var instance in group.Deployments)
                content.Children.Add(Deployment(group, instance));

            var header = new StackPanel { Spacing = 3 };
            header.Children.Add(Heading(group.Title));
            int count = group.Deployments.Length;
            header.Children.Add(Detail($"{group.AdapterId}  |  {group.Versions[0].Version}  |  {count} deployment{(count == 1 ? "" : "s")}" +
                (group.NeedsAttention ? "  |  Needs attention" : "")));
            var package = new Expander
            {
                Header = header,
                Content = content,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                IsExpanded = groups.Length == 1 || _expanded.Contains(group.AdapterId) || !string.IsNullOrWhiteSpace(Search.Text),
            };
            AutomationProperties.SetAutomationId(package, "AdapterPackage." + group.AdapterId);
            package.Expanding += (_, _) => _expanded.Add(group.AdapterId);
            package.Collapsed += (_, _) => _expanded.Remove(group.AdapterId);
            InstalledAdaptersList.Children.Add(package);
        }
    }

    private StackPanel Deployment(AdapterDeploymentGroup group, MirrorPulseControlInstance item)
    {
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        AutomationProperties.SetAutomationId(panel, "AdapterDeployment." + item.InstanceId);
        var configure = ActionButton("Configure", "AdapterInstanceConfigure",
            () => Frame.Navigate(typeof(InstanceConfigurationPage), InstanceId.Parse(item.InstanceId)));
        configure.IsEnabled = item.ConfigurationRevision is not null;
        var remove = ActionButton("Delete", "AdapterInstanceRemove", async () => await ConfirmRemovalAsync(item));
        panel.Children.Add(Row(Heading(item.DisplayName), configure, remove));
        int current = Array.FindIndex(group.Versions, version => version.InstallId == item.InstallId);
        var state = item.Deployment;
        var folder = _topology!.Roots.FirstOrDefault(root => root.InstanceId == item.InstanceId)?.DirectoryName;
        string running = state?.EffectiveVersion is { } live ? $" ({live})" : "";
        panel.Children.Add(Detail($"{folder}  |  Selected {group.Versions[current].Version}  |  {state?.EffectiveState}{running}"));
        if (item.HealthIssues is { Count: > 0 } issues)
        {
            panel.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Warning,
                Title = issues.Any(issue => issue.RequiresConfiguration) ? "Configuration needs attention" : "Adapter health",
                Message = string.Join(Environment.NewLine, issues.Select(AdapterHealthText.Describe)),
            });
        }

        var toggle = new ToggleSwitch { IsOn = item.Enabled, OnContent = "Sync on", OffContent = "Sync off" };
        AutomationProperties.SetAutomationId(toggle, "AdapterEnableToggle");
        AutomationProperties.SetName(toggle, "Synchronize " + item.DisplayName);
        toggle.Toggled += async (_, _) => await RunAsync(async () =>
        {
            bool enabled = toggle.IsOn;
            await AppControl.Client.SetInstanceEnabledAsync(item.InstanceId, enabled);
            return enabled ? "Synchronization enabled." : "Synchronization paused. Local files are retained.";
        });
        var check = ActionButton("Check for updates", "AdapterCheckUpdate", async () =>
            await RunAsync(() => CheckUpdateAsync(item)));
        panel.Children.Add(Row(toggle, check));
        if (state?.EffectiveState is MirrorPulseDeploymentEffectiveState.Quarantined or MirrorPulseDeploymentEffectiveState.Failed)
            panel.Children.Add(ActionButton("Retry Worker", "AdapterWorkerRetry", async () => await RunAsync(async () =>
            {
                await AppControl.Client.RetryInstanceAsync(item.InstanceId);
                return "Worker retry requested.";
            })));
        if (group.Versions.Length > 1)
        {
            var choices = VersionList(group, current, "Version for " + item.DisplayName);
            var apply = ActionButton("Switch version", "AdapterSwitchVersion", async () => await RunAsync(async () =>
            {
                await AppControl.Client.SelectInstallationAsync(item.InstanceId, group.Versions[choices.SelectedIndex].InstallId);
                return "The selected version was applied to this deployment.";
            }));
            apply.IsEnabled = false;
            choices.SelectionChanged += (_, _) => apply.IsEnabled = choices.SelectedIndex >= 0 && choices.SelectedIndex != current;
            panel.Children.Add(Row(choices, apply));
        }
        return panel;
    }

    private async Task ConfirmUninstallAsync(AdapterDeploymentGroup group, MirrorPulseControlInstallation selected)
    {
        if (group.Deployments.Any(item => item.InstallId == selected.InstallId ||
            item.Deployment?.EffectiveInstallId == selected.InstallId))
        {
            ShowNotice("Move deployments to another version and stop any remaining Workers first.", InfoBarSeverity.Warning);
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"Uninstall {group.Title} {selected.Version}?",
            Content = $"Only installation {selected.InstallId} will be removed. Other versions and remote files will stay in place.",
            PrimaryButtonText = "Uninstall",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await RunAsync(async () =>
        {
            await AppControl.Client.RemoveAdapterAsync(group.AdapterId, selected.InstallId);
            return "Adapter version uninstalled.";
        });
    }

    private async Task ConfirmRemovalAsync(MirrorPulseControlInstance item)
    {
        if (item.Enabled)
        {
            ShowNotice("Turn off synchronization before deleting this deployment.", InfoBarSeverity.Warning);
            return;
        }
        if (_busy) return;
        _busy = true;
        IsEnabled = false;
        try { await AppControl.Client.PreviewInstanceRemovalAsync(item); }
        catch (Exception error)
        {
            ShowNotice(error.Message, InfoBarSeverity.Warning);
            return;
        }
        finally { _busy = false; IsEnabled = true; }
        if (!ReferenceEquals(Frame?.Content, this)) return;
        string? folder = _topology!.Roots.FirstOrDefault(root => root.InstanceId == item.InstanceId)?.DirectoryName;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"Delete {item.DisplayName}?",
            Content = $"Settings and credentials will be removed. The folder {folder} will remain offline and its name stays reserved. Online-only files will be unavailable. Remote data and other deployments are unchanged.",
            PrimaryButtonText = "Delete deployment",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await RunAsync(async () =>
        {
            await AppControl.Client.RemoveInstanceAsync(item, true);
            return "Deployment removed. Local files were retained offline.";
        });
    }

    private async Task<string?> CheckUpdateAsync(MirrorPulseControlInstance instance)
    {
        var check = await AppControl.Client.CheckInstanceUpdateAsync(instance.InstanceId);
        if (check.OfferId is not { } offerId)
            return check.Availability switch
            {
                AdapterUpdateAvailability.AlreadyInstalled => $"Version {check.AvailableVersion} is installed. Select it to switch this deployment.",
                AdapterUpdateAvailability.Current => $"Version {check.CurrentVersion} is current.",
                AdapterUpdateAvailability.Offline => "Start synchronization before checking for updates.",
                _ => "This Adapter does not offer update checks.",
            };
        if (!IsLoaded) return null;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"Install Adapter version {check.AvailableVersion}?",
            Content = $"Source: {check.Source}{Environment.NewLine}After installation, select the new version to switch this deployment.",
            PrimaryButtonText = "Install version",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        var installed = await AppControl.Client.InstallInstanceUpdateAsync(offerId);
        return $"Installed version {installed.Version}. Select it to switch this deployment.";
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private static TextBlock Detail(string text) => new() { Text = text, Opacity = 0.76, FontSize = 13, TextWrapping = TextWrapping.Wrap };

    private static ComboBox VersionList(AdapterDeploymentGroup group, int selected, string label)
    {
        var box = new ComboBox { ItemsSource = group.Versions.Select(item => item.Version).ToArray(), SelectedIndex = selected };
        AutomationProperties.SetName(box, label);
        return box;
    }

    private static Button ActionButton(string title, string id, Action action)
    {
        var button = new Button { Content = title };
        AutomationProperties.SetAutomationId(button, id);
        button.Click += (_, _) => action();
        return button;
    }

    private static Grid Row(FrameworkElement leading, params Button[] actions)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        leading.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(leading);
        foreach (var action in actions)
        {
            Grid.SetColumn(action, grid.ColumnDefinitions.Count);
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(action);
        }
        return grid;
    }

    private void SyncStatusButton_Click(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(SyncStatusPage));
    private void InstallAdapterButton_Click(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(AdapterInstallPage));
}
