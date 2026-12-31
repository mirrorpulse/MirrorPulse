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
    private bool _hasDeployments;
    private bool _readFailed;
    private DeploymentRow[] _rows = [];
    private sealed record DeploymentRow(string Id, string Name, string Phase, string? Reason);
    private static bool Direct => ProductInfo.Edition.DirectAdapterId is not null;

    public MainPage()
    {
        InitializeComponent();
        OptionalContent.Track(Attention);
        Welcome.Text = AppLanguage.Format("QuickStart.Welcome", ProductInfo.Name);
        Loaded += async (_, _) => await LoadAsync();
        Unloaded += (_, _) => _load?.Cancel();
    }

    private void Conflicts_Click(object sender, RoutedEventArgs args) => Frame.Navigate(typeof(NotificationsPage));
    private void ConfigureStorageButton_Click(object sender, RoutedEventArgs args) => Frame.Navigate(typeof(InstanceConfigurationPage));

    private async void SyncDetails_Expanding(Expander sender, ExpanderExpandingEventArgs args)
    {
        if (SyncDetails.Content is SyncStatusPage details) await details.RefreshAsync();
        else SyncDetails.Content = new SyncStatusPage();
    }

    private async void Reload_Click(object sender, RoutedEventArgs args) => await LoadAsync(reconnect: true);
    internal Task RefreshAsync() => LoadAsync();

    internal void ObserveStatus(MirrorPulseAppStatusResponse status)
    {
        if (_load is not null || !IsLoaded || !ReferenceEquals(Frame?.Content, this)) return;
        Render(status, allowNavigation: _readFailed);
    }

    private void GetStartedButton_Click(object sender, RoutedEventArgs e) =>
        Frame.Navigate(_hasDeployments ? typeof(InstalledAdaptersPage) : typeof(QuickStartPage));

    private async Task LoadAsync(bool reconnect = false)
    {
        _load?.Cancel();
        using var request = new CancellationTokenSource();
        _load = request;
        HomeProgress.Visibility = Visibility.Visible;
        Overview.Visibility = Counts.Visibility = SyncDetails.Visibility = OpenConflicts.Visibility = Visibility.Collapsed;
        Deployments.Children.Clear();
        _rows = [];
        StartupStatusText.Text = AppLanguage.Get("Home.Reading");
        Reload.IsEnabled = false;
        GetStartedButton.IsEnabled = false;
        try
        {
            if (reconnect) await AppControl.EnsureReadyAsync(request.Token);
            var status = await AppControl.Client.GetStatusAsync(request.Token);
            if (request.IsCancellationRequested || !ReferenceEquals(Frame?.Content, this)) return;
            if (status.Error is not null) throw new InvalidOperationException();
            Render(status);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!request.IsCancellationRequested)
            {
                _readFailed = true;
                StartupStatusText.Text = AppLanguage.Get("QuickStart.Retry");
                LiveRegion.Announce(StartupStatusText);
            }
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

    private void Render(MirrorPulseAppStatusResponse status, bool allowNavigation = true)
    {
        _readFailed = false;
        _hasDeployments = status.Instances.Count > 0;
        Welcome.Text = _hasDeployments ? AppLanguage.Get("Sync.Status") : AppLanguage.Format("QuickStart.Welcome", ProductInfo.Name);
        ConfigureStorageButton.Visibility = Direct && _hasDeployments ? Visibility.Visible : Visibility.Collapsed;
        GetStartedButton.Visibility = Direct && _hasDeployments ? Visibility.Collapsed : Visibility.Visible;
        if (allowNavigation && !_hasDeployments && QuickStartPage.ShouldOffer && !Frame.BackStack.Any(entry => entry.SourcePageType == typeof(QuickStartPage)))
        {
            Frame.Navigate(typeof(QuickStartPage));
            return;
        }
        var ordered = status.Instances.OrderByDescending(NeedsAttention)
            .ThenBy(item => item.DisplayName, StringComparer.Create(AppLanguage.Text.Culture, ignoreCase: true)).ToArray();
        int attention = ordered.Count(NeedsAttention);
        GetStartedButton.Content = AppLanguage.Get(_hasDeployments ? "Home.Manage" : "QuickStart.Title");
        string summary = ordered.Length == 0
            ? AppLanguage.Get("Home.Empty")
            : AppLanguage.Format("Home.Deployments", ordered.Length, ordered.Count(item => item.WorkerConnected == true));
        Counts.Text = AppLanguage.Format("Home.Counts", status.PendingUploads, status.PendingRemoteConflicts, status.PendingUploadConflicts);
        Attention.IsOpen = attention > 0 || status.BackgroundFailures is { Count: > 0 };
        Attention.Message = AppLanguage.Get(attention > 0 ? "Home.Review" : "Home.Background");
        var rows = ordered.Select(Describe).ToArray();
        if (!rows.SequenceEqual(_rows))
        {
            if (!rows.Select(row => row.Id).SequenceEqual(_rows.Select(row => row.Id)))
            {
                Deployments.Children.Clear();
                foreach (var row in rows) AddDeployment(row);
            }
            else
            {
                for (int i = 0; i < rows.Length; i++)
                    if (rows[i] != _rows[i]) UpdateDeployment((Button)Deployments.Children[i], rows[i]);
            }
            _rows = rows;
        }
        Counts.Visibility = SyncDetails.Visibility = OpenConflicts.Visibility = Visibility.Visible;
        FoldersHeading.Visibility = _hasDeployments ? Visibility.Visible : Visibility.Collapsed;
        Overview.Visibility = _hasDeployments || Attention.IsOpen ? Visibility.Visible : Visibility.Collapsed;
        if (StartupStatusText.Text != summary)
        {
            StartupStatusText.Text = summary;
            LiveRegion.Announce(StartupStatusText);
        }
    }

    private static bool NeedsAttention(MirrorPulseAppInstanceStatus item) =>
        AdapterDeploymentGroup.RequiresAttention(item.Deployment, item.HealthIssues);

    private static DeploymentRow Describe(MirrorPulseAppInstanceStatus item)
    {
        string phase = item.Enabled
            ? AppLanguage.Text.Strings.GetValueOrDefault("Deployment." + item.Phase) ?? AppLanguage.Text.LeftToRight(item.Phase)
            : AppLanguage.Get("Deployment.Disabled");
        string? reason = null;
        if (NeedsAttention(item))
        {
            reason = item.HealthIssues is { Count: > 0 } issues
                ? string.Join(Environment.NewLine, issues.Select(AdapterHealthText.Describe))
                : item.Deployment?.Reason == MirrorPulseDeploymentStateReason.ConfigurationRequired
                    ? AppLanguage.Get("Deployment.ConfigurationRequired") : AppLanguage.Get("Home.Review");
        }
        return new(item.InstanceId, item.DisplayName, phase, reason);
    }

    private static void UpdateDeployment(Button button, DeploymentRow row)
    {
        var content = new StackPanel { Spacing = 4 };
        content.Children.Add(new TextBlock { Text = row.Name, TextWrapping = TextWrapping.Wrap, FontSize = 17 });
        content.Children.Add(new TextBlock { Text = row.Phase, TextWrapping = TextWrapping.Wrap });
        if (row.Reason is not null)
            content.Children.Add(new TextBlock { Text = row.Reason, TextWrapping = TextWrapping.Wrap });
        button.Content = content;
        AutomationProperties.SetName(button, AppLanguage.Format("Home.ConfigureDeployment", row.Name, row.Phase));
    }

    private void AddDeployment(DeploymentRow row)
    {
        var id = InstanceId.Parse(row.Id);
        var button = new Button
        {
            Padding = new Thickness(16, 12, 16, 12),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(button, "HomeConfigure." + row.Id);
        UpdateDeployment(button, row);
        button.Click += (_, _) => Frame.Navigate(typeof(InstanceConfigurationPage), id);
        Deployments.Children.Add(button);
    }
}
