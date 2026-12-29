using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.Storage.Pickers;
using MirrorPulse.Control.Client;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Core;
using MirrorPulse.Core.Contracts;

namespace MirrorPulse.App;

/// <summary>
/// Provides the user flow for installing a packaged Adapter.
/// </summary>
public sealed partial class AdapterInstallPage : Page
{
    public AdapterInstallPage()
    {
        InitializeComponent();
        OptionalContent.Track(InstallResult, InstallStatusBar);
        EditionNotice.Text = AppLanguage.Format("Install.ScopedChoose", ProductInfo.Name);
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string packagePath &&
            string.Equals(Path.GetExtension(packagePath), ".mpadapter", StringComparison.OrdinalIgnoreCase))
        {
            PackagePathTextBox.Text = packagePath;
            PackagePathTextBox.IsReadOnly = true;
            BrowseButton.Visibility = VerifyKey.Visibility = Publishers.Visibility = Visibility.Collapsed;
            InstallButton.IsEnabled = false;
            try
            {
                var review = await AppControl.Client.ReviewAdapterAsync(new(packagePath));
                InstallResult.Text = AdapterReviewText.Describe(review, AppLanguage.Text);
                InstallButton.IsEnabled = review.Trusted;
                AutomationProperties.SetAutomationId(InstallResult, "InstallResult.verified");
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                ShowReviewFailure(error);
            }
        }
    }

    private void ShowReviewFailure(Exception error)
    {
        InstallResult.Text = error is MirrorPulseControlException control
            ? ControlMessageText.Describe(control.Error.Code, AppLanguage.Text) : AppLanguage.Get("Install.Failed");
        AutomationProperties.SetAutomationId(InstallResult, "InstallResult.failed");
    }

    private void SetBusy(bool busy)
    {
        BrowseButton.IsEnabled = Dismiss.IsEnabled = PackagePathTextBox.IsEnabled = !busy;
        VerifyKey.IsEnabled = Publishers.IsEnabled = InstallButton.IsEnabled = !busy;
        foreach (var button in PublisherRows.Children.OfType<Button>()) button.IsEnabled = !busy;
    }

    private async void VerifyKey_Click(object sender, RoutedEventArgs e)
    {
        if (PackagePathTextBox.IsReadOnly) return;
        if (string.IsNullOrWhiteSpace(PackagePathTextBox.Text))
        {
            InstallResult.Text = AppLanguage.Get("Install.Choose");
            return;
        }
        SetBusy(true);
        try
        {
            string path = Path.GetFullPath(PackagePathTextBox.Text.Trim());
            var picker = new FileOpenPicker(((App)Application.Current).CurrentWindow.AppWindow.Id)
            {
                FileTypeFilter = { ".pem" },
            };
            var selection = await picker.PickSingleFileAsync();
            if (selection is null || !ReferenceEquals(Frame?.Content, this)) return;
            string pem = await AdapterReviewText.ReadPublicKeyAsync(selection.Path);
            var review = await AppControl.Client.ReviewAdapterAsync(new(path, pem));
            if (!ReferenceEquals(Frame?.Content, this)) return;
            string description = AdapterReviewText.Describe(review, AppLanguage.Text);
            if (!review.Trusted)
            {
                var input = new TextBox
                {
                    Header = new TextBlock { Text = AppLanguage.Get("Install.Pin"), TextWrapping = TextWrapping.Wrap },
                    MaxLength = 64,
                    FlowDirection = FlowDirection.LeftToRight
                };
                AutomationProperties.SetAutomationId(input, "IndependentFingerprint");
                var content = new StackPanel { Spacing = 12 };
                content.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap });
                content.Children.Add(input);
                var dialog = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    Title = AppLanguage.Get("Install.VerifyKey"),
                    Content = new ScrollViewer { Content = content, MaxHeight = 400 },
                    PrimaryButtonText = AppLanguage.Get("Install.Trust"),
                    IsPrimaryButtonEnabled = false,
                    CloseButtonText = AppLanguage.Get("Common.Cancel"),
                    DefaultButton = ContentDialogButton.Close,
                };
                input.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled =
                    string.Equals(input.Text, review.Identity.KeySha256, StringComparison.OrdinalIgnoreCase);
                if (await dialog.ShowAsync() != ContentDialogResult.Primary || !ReferenceEquals(Frame?.Content, this)) return;
                await AppControl.Client.TrustAdapterPublisherAsync(new(path, pem, review, input.Text));
            }
            InstallResult.Text = AdapterReviewText.Describe(await AppControl.Client.ReviewAdapterAsync(new(path)), AppLanguage.Text);
            AutomationProperties.SetAutomationId(InstallResult, "InstallResult.verified");
            await LoadPublishersAsync();
        }
        catch (Exception error) when (error is not OutOfMemoryException) { ShowReviewFailure(error); }
        finally { SetBusy(false); }
    }

    private async void Publishers_Click(object sender, RoutedEventArgs e)
    {
        SetBusy(true);
        try { await LoadPublishersAsync(); }
        catch (Exception error) when (error is not OutOfMemoryException) { InstallResult.Text = AppLanguage.Get("Install.Failed"); }
        finally { SetBusy(false); }
    }

    private async Task LoadPublishersAsync()
    {
        PublisherRows.Visibility = Visibility.Collapsed;
        PublisherRows.Children.Clear();
        var publishers = await AppControl.Client.ListAdapterPublishersAsync();
        PublisherRows.Visibility = Visibility.Visible;
        if (publishers.Count == 0) PublisherRows.Children.Add(new TextBlock { Text = AppLanguage.Get("Install.None") });
        foreach (var publisher in publishers)
        {
            string identity = AdapterReviewText.Describe(publisher, AppLanguage.Text);
            PublisherRows.Children.Add(new TextBlock { Text = identity, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
            var revoke = new Button { Content = AppLanguage.Get("Install.Revoke"), Tag = publisher };
            AutomationProperties.SetName(revoke, AppLanguage.Get("Install.Revoke") + " " + publisher.AdapterId);
            AutomationProperties.SetAutomationId(revoke, "RevokePublisher." + publisher.AdapterId);
            revoke.Click += Revoke_Click;
            PublisherRows.Children.Add(revoke);
        }
    }

    private async void Revoke_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AdapterPublisher publisher }) return;
        SetBusy(true);
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = AppLanguage.Get("Install.Revoke"),
                Content = AdapterReviewText.Describe(publisher, AppLanguage.Text) + Environment.NewLine + AppLanguage.Get("Install.RevokeEffect"),
                PrimaryButtonText = AppLanguage.Get("Install.Revoke"),
                CloseButtonText = AppLanguage.Get("Common.Cancel"),
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            await AppControl.Client.RevokeAdapterPublisherAsync(new(publisher.AdapterId, publisher.KeySha256));
            InstallResult.Text = string.Empty;
            await LoadPublishersAsync();
        }
        catch (Exception error) when (error is not OutOfMemoryException) { InstallResult.Text = AppLanguage.Get("Install.Failed"); }
        finally { SetBusy(false); }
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

        SetBusy(true);
        InstallStatusBar.IsOpen = false;
        InstallResult.Text = "";
        AutomationProperties.SetAutomationId(InstallResult, "Installing");
        try
        {
            string path = Path.GetFullPath(PackagePathTextBox.Text.Trim());
            AdapterPackageReview review;
            try { review = await AppControl.Client.ReviewAdapterAsync(new(path)); }
            catch (Exception error) when (error is not OutOfMemoryException) { ShowReviewFailure(error); return; }
            if (!ReferenceEquals(Frame?.Content, this)) return;
            var confirm = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = AppLanguage.Get("Adapter.Install"),
                Content = AdapterReviewText.Describe(review, AppLanguage.Text),
                PrimaryButtonText = AppLanguage.Get("Common.Install"),
                CloseButtonText = AppLanguage.Get("Common.Cancel"),
                DefaultButton = ContentDialogButton.Close,
            };
            if (!review.Trusted || await confirm.ShowAsync() != ContentDialogResult.Primary)
            {
                InstallResult.Text = AppLanguage.Get("Install.Cancelled");
                AutomationProperties.SetAutomationId(InstallResult, "InstallResult.cancelled");
                return;
            }
            var result = await ((App)Application.Current).CurrentWindow.RunOperationAsync(
                new(Guid.NewGuid(), MirrorPulseControlCommands.AdapterInstall, path, PackageSha256: review.PackageSha256),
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
            SetBusy(false);
        }
    }
}
