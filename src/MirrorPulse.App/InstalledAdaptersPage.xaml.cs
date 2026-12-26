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
            ShowNotice(FailureText(error), InfoBarSeverity.Error);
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
        string emptyMessage = AppLanguage.Get(_topology.Installations.Count == 0 ? "Adapters.Empty" : "Adapters.NoMatches");
        bool showEmpty = groups.Length == 0;
        bool announceEmpty = showEmpty && (EmptyStateText.Visibility != Visibility.Visible || EmptyStateText.Text != emptyMessage);
        EmptyStateText.Text = emptyMessage;
        AutomationProperties.SetName(EmptyStateText, emptyMessage);
        EmptyStateText.Visibility = showEmpty ? Visibility.Visible : Visibility.Collapsed;
        if (announceEmpty) LiveRegion.Announce(EmptyStateText);
        foreach (var group in groups)
        {
            var content = new StackPanel { Spacing = 14 };
            var versions = VersionList(group, 0, AppLanguage.Get("Adapters.NewVersionLabel"));
            var create = ActionButton(AppLanguage.Get("Adapters.NewDeployment"), "AdapterInstanceCreate", () =>
                Frame.Navigate(typeof(InstanceConfigurationPage), group.Versions[versions.SelectedIndex].InstallId));
            var uninstall = ActionButton(AppLanguage.Get("Adapters.Uninstall"), "AdapterVersionUninstall", async () =>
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
            header.Children.Add(Detail(AppLanguage.Format("Adapters.GroupSummary", MachineText(group.AdapterId),
                MachineText(group.Versions[0].Version), count) +
                (group.NeedsAttention ? "  |  " + AppLanguage.Get("Home.Attention") : "")));
            var package = new Expander
            {
                Header = header,
                Content = content,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                IsExpanded = groups.Length == 1 || _expanded.Contains(group.AdapterId) || !string.IsNullOrWhiteSpace(Search.Text),
            };
            AutomationProperties.SetAutomationId(package, "AdapterPackage." + group.AdapterId);
            AutomationProperties.SetName(package, group.Title);
            package.Expanding += (_, _) => _expanded.Add(group.AdapterId);
            package.Collapsed += (_, _) => _expanded.Remove(group.AdapterId);
            InstalledAdaptersList.Children.Add(package);
        }
    }

    private StackPanel Deployment(AdapterDeploymentGroup group, MirrorPulseControlInstance item)
    {
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        AutomationProperties.SetAutomationId(panel, "AdapterDeployment." + item.InstanceId);
        var configure = ActionButton(AppLanguage.Get("Adapters.Configure"), "AdapterInstanceConfigure",
            () => Frame.Navigate(typeof(InstanceConfigurationPage), InstanceId.Parse(item.InstanceId)));
        configure.IsEnabled = item.ConfigurationRevision is not null;
        var remove = ActionButton(AppLanguage.Get("Adapters.Delete"), "AdapterInstanceRemove", async () => await ConfirmRemovalAsync(item));
        panel.Children.Add(Row(Heading(item.DisplayName), configure, remove));
        int current = Array.FindIndex(group.Versions, version => version.InstallId == item.InstallId);
        var state = item.Deployment;
        var folder = _topology!.Roots.FirstOrDefault(root => root.InstanceId == item.InstanceId)?.DirectoryName;
        string running = state?.EffectiveVersion is { } live ? $" ({MachineText(live)})" : "";
        panel.Children.Add(Detail(AppLanguage.Format("Adapters.DeploymentSummary", MachineText(folder),
            MachineText(group.Versions[current].Version), MachineText(state?.EffectiveState.ToString()), running)));
        if (item.HealthIssues is { Count: > 0 } issues)
        {
            panel.Children.Add(new InfoBar
            {
                IsOpen = true,
                IsClosable = false,
                Severity = InfoBarSeverity.Warning,
                Title = AppLanguage.Get(issues.Any(issue => issue.RequiresConfiguration) ? "Adapters.HealthConfig" : "Adapters.Health"),
                Message = string.Join(Environment.NewLine, issues.Select(AdapterHealthText.Describe)),
            });
        }

        var toggle = new ToggleSwitch
        {
            IsOn = item.Enabled,
            OnContent = AppLanguage.Get("Adapters.SyncOn"),
            OffContent = AppLanguage.Get("Adapters.SyncOff"),
        };
        AutomationProperties.SetAutomationId(toggle, "AdapterEnableToggle");
        AutomationProperties.SetName(toggle, AppLanguage.Format("Adapters.SyncLabel", item.DisplayName));
        toggle.Toggled += async (_, _) => await RunAsync(async () =>
        {
            bool enabled = toggle.IsOn;
            await AppControl.Client.SetInstanceEnabledAsync(item.InstanceId, enabled);
            return AppLanguage.Get(enabled ? "Adapters.SyncOn" : "Adapters.SyncPaused");
        });
        var check = ActionButton(AppLanguage.Get("Adapters.CheckUpdate"), "AdapterCheckUpdate", async () =>
            await RunAsync(() => CheckUpdateAsync(item)));
        panel.Children.Add(Row(toggle, check));
        if (state?.EffectiveState is MirrorPulseDeploymentEffectiveState.Quarantined or MirrorPulseDeploymentEffectiveState.Failed)
            panel.Children.Add(ActionButton(AppLanguage.Get("Adapters.RetryWorker"), "AdapterWorkerRetry", async () => await RunAsync(async () =>
            {
                await AppControl.Client.RetryInstanceAsync(item.InstanceId);
                return AppLanguage.Get("Adapters.RetryRequested");
            })));
        if (group.Versions.Length > 1)
        {
            var choices = VersionList(group, current, AppLanguage.Format("Adapters.DeployedVersionLabel", item.DisplayName));
            var apply = ActionButton(AppLanguage.Get("Adapters.SwitchVersion"), "AdapterSwitchVersion", async () => await RunAsync(async () =>
            {
                await AppControl.Client.SelectInstallationAsync(item.InstanceId, group.Versions[choices.SelectedIndex].InstallId);
                return AppLanguage.Get("Adapters.SwitchComplete");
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
            ShowNotice(AppLanguage.Get("Adapters.VersionInUse"), InfoBarSeverity.Warning);
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = AppLanguage.Format("Adapters.UninstallTitle", group.Title, MachineText(selected.Version)),
            Content = AppLanguage.Format("Adapters.UninstallEffect", MachineText(selected.InstallId)),
            PrimaryButtonText = AppLanguage.Get("Adapters.Uninstall"),
            CloseButtonText = AppLanguage.Get("Common.Cancel"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await RunAsync(async () =>
        {
            await AppControl.Client.RemoveAdapterAsync(group.AdapterId, selected.InstallId);
            return AppLanguage.Get("Adapters.UninstallComplete");
        });
    }

    private async Task ConfirmRemovalAsync(MirrorPulseControlInstance item)
    {
        if (item.Enabled)
        {
            ShowNotice(AppLanguage.Get("Adapters.StopBeforeDelete"), InfoBarSeverity.Warning);
            return;
        }
        if (_busy) return;
        _busy = true;
        IsEnabled = false;
        try { await AppControl.Client.PreviewInstanceRemovalAsync(item); }
        catch (Exception error)
        {
            ShowNotice(FailureText(error), InfoBarSeverity.Warning);
            return;
        }
        finally { _busy = false; IsEnabled = true; }
        if (!ReferenceEquals(Frame?.Content, this)) return;
        string? folder = _topology!.Roots.FirstOrDefault(root => root.InstanceId == item.InstanceId)?.DirectoryName;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = AppLanguage.Format("Adapters.DeleteTitle", item.DisplayName),
            Content = AppLanguage.Format("Adapters.DeleteEffect", MachineText(folder)),
            PrimaryButtonText = AppLanguage.Get("Adapters.DeleteDeployment"),
            CloseButtonText = AppLanguage.Get("Common.Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await RunAsync(async () =>
        {
            await AppControl.Client.RemoveInstanceAsync(item, true);
            return AppLanguage.Get("Adapters.DeleteComplete");
        });
    }

    private async Task<string?> CheckUpdateAsync(MirrorPulseControlInstance instance)
    {
        var check = await AppControl.Client.CheckInstanceUpdateAsync(instance.InstanceId);
        if (check.OfferId is not { } offerId)
            return check.Availability switch
            {
                AdapterUpdateAvailability.AlreadyInstalled => AppLanguage.Format("Adapters.UpdateInstalled", MachineText(check.AvailableVersion)),
                AdapterUpdateAvailability.Current => AppLanguage.Format("Adapters.UpdateCurrent", MachineText(check.CurrentVersion)),
                AdapterUpdateAvailability.Offline => AppLanguage.Get("Adapters.UpdateOffline"),
                _ => AppLanguage.Get("Adapters.UpdateUnsupported"),
            };
        if (!IsLoaded) return null;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = AppLanguage.Format("Adapters.UpdateTitle", MachineText(check.AvailableVersion)),
            Content = new ScrollViewer
            {
                MaxHeight = 400,
                Content = Detail(AdapterReviewText.DescribeUpdate(check, AppLanguage.Text) +
                    AppLanguage.Format("Adapters.UpdateEffect", MachineText(check.Source))),
            },
            PrimaryButtonText = AppLanguage.Get("Common.Install"),
            CloseButtonText = AppLanguage.Get("Common.Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        var installed = await AppControl.Client.InstallInstanceUpdateAsync(offerId);
        return AppLanguage.Format("Adapters.UpdateInstalled", MachineText(installed.Version));
    }

    private static string FailureText(Exception failure) => failure is MirrorPulseControlException control
        ? ControlMessageText.Describe(control.Error.Code, AppLanguage.Text) : AppLanguage.Get("Error.General");

    private static string MachineText(string? value) => value is null ? string.Empty : AppLanguage.Text.LeftToRight(value);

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
