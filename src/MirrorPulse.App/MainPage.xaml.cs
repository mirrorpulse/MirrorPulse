using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using MirrorPulse.Control.Client;
using MirrorPulse.Core;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;

namespace MirrorPulse.App;

public sealed partial class MainPage : Page
{
    private CancellationTokenSource? _load;
    private static bool Direct => ProductInfo.Edition.DirectAdapterId is not null;

    public MainPage()
    {
        InitializeComponent();
        Welcome.Text = $"Welcome to {ProductInfo.Name}";
        if (Direct) GetStartedButton.Content = "Open storage";
        Loaded += async (_, _) => await LoadAsync();
        Unloaded += (_, _) => _load?.Cancel();
    }

    private void Conflicts_Click(object sender, RoutedEventArgs args) => Frame.Navigate(typeof(NotificationsPage));
    private void Sync_Click(object sender, RoutedEventArgs args) => Frame.Navigate(typeof(SyncStatusPage));
    private async void Reload_Click(object sender, RoutedEventArgs args) => await LoadAsync(reconnect: true);

    private async void GetStartedButton_Click(object sender, RoutedEventArgs e)
    {
        if (Direct) await LoadAsync();
        else Frame.Navigate(typeof(InstalledAdaptersPage));
    }

    private async Task LoadAsync(bool reconnect = false)
    {
        _load?.Cancel();
        using var request = new CancellationTokenSource();
        _load = request;
        HomeProgress.Visibility = Visibility.Visible;
        Overview.Visibility = Visibility.Collapsed;
        Deployments.Children.Clear();
        StartupStatusText.Text = "Reading storage status…";
        Reload.IsEnabled = false;
        GetStartedButton.IsEnabled = !Direct;
        try
        {
            if (reconnect) await AppControl.EnsureReadyAsync(request.Token);
            if (Direct)
            {
                var topology = await AppControl.Client.GetAdapterTopologyAsync(request.Token);
                if (!request.IsCancellationRequested && ReferenceEquals(Frame?.Content, this))
                    Frame.Navigate(topology.Instances.Count == 0 ? typeof(InstanceConfigurationPage) : typeof(SyncStatusPage));
                return;
            }
            var status = await AppControl.Client.GetStatusAsync(request.Token);
            if (request.IsCancellationRequested || !ReferenceEquals(Frame?.Content, this)) return;
            if (status.Error is not null) throw new InvalidOperationException();
            var ordered = status.Instances.OrderByDescending(NeedsAttention)
                .ThenBy(item => item.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToArray();
            int attention = ordered.Count(NeedsAttention);
            GetStartedButton.Content = ordered.Length == 0 ? "Get started" : "Manage Adapters";
            StartupStatusText.Text = ordered.Length == 0
                ? "No storage connected. Choose an Adapter to set up your first folder."
                : $"{ordered.Length} deployments  ·  {ordered.Count(item => item.WorkerConnected == true)} connected";
            Counts.Text = $"{status.PendingUploads} pending uploads  ·  {status.PendingRemoteConflicts} remote conflicts  ·  {status.PendingUploadConflicts} upload conflicts";
            Attention.IsOpen = attention > 0 || status.BackgroundFailures is { Count: > 0 };
            Attention.Message = attention > 0 ? $"Review the first {attention} deployments below." : "Check sync details for background errors.";
            foreach (var item in ordered) AddDeployment(item);
            Overview.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!request.IsCancellationRequested) StartupStatusText.Text = "Storage status is unavailable. Check the Host and refresh.";
        }
        finally
        {
            if (ReferenceEquals(request, _load))
            {
                _load = null;
                HomeProgress.Visibility = Visibility.Collapsed;
                Reload.IsEnabled = GetStartedButton.IsEnabled = true;
            }
        }
    }

    private static bool NeedsAttention(MirrorPulseAppInstanceStatus item) =>
        AdapterDeploymentGroup.RequiresAttention(item.Deployment, item.HealthIssues);

    private void AddDeployment(MirrorPulseAppInstanceStatus item)
    {
        var id = InstanceId.Parse(item.InstanceId);
        var content = new StackPanel { Spacing = 4 };
        content.Children.Add(new TextBlock { Text = item.DisplayName, TextWrapping = TextWrapping.Wrap, FontSize = 17 });
        string phase = item.Enabled ? item.Phase : "Disabled";
        content.Children.Add(new TextBlock { Text = $"{phase}  ·  Configure", TextWrapping = TextWrapping.Wrap });
        if (NeedsAttention(item))
        {
            string reason = item.HealthIssues is { Count: > 0 } issues
                ? string.Join(Environment.NewLine, issues.Select(AdapterHealthText.Describe))
                : item.Deployment?.Reason == MirrorPulseDeploymentStateReason.ConfigurationRequired
                    ? "Complete the missing settings." : "Worker unavailable. Review this deployment in Adapter management.";
            content.Children.Add(new TextBlock { Text = reason, TextWrapping = TextWrapping.Wrap });
        }
        var button = new Button
        {
            Content = content,
            Padding = new Thickness(16, 12, 16, 12),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(button, "HomeConfigure." + item.InstanceId);
        AutomationProperties.SetName(button, $"Configure {item.DisplayName}, {phase}");
        button.Click += (_, _) => Frame.Navigate(typeof(InstanceConfigurationPage), id);
        Deployments.Children.Add(button);
    }
}
