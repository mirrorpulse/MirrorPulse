using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
using MirrorPulse.Control.Client;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Core;

namespace MirrorPulse.App;

public sealed partial class MainWindow
{
    private async Task<bool> SelectInitialDirectoryAsync()
    {
        var edition = ProductInfo.Edition;
        if (!string.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
            edition.InstallationDirectory, StringComparison.OrdinalIgnoreCase)) return true;
        using var key = Registry.CurrentUser.OpenSubKey(edition.UserRegistryKey);
        if (key?.GetValue("SyncLocation") is not null) return true;

        var path = new TextBox
        {
            Header = AppLanguage.Get("Location.Folder"),
            Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), edition.IdentityPrefix),
            FlowDirection = FlowDirection.LeftToRight,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(path, "InitialSyncLocation");
        var browse = new Button { Content = AppLanguage.Get("Common.Browse") };
        var status = new TextBlock { Text = AppLanguage.Get("Location.Help"), TextWrapping = TextWrapping.Wrap };
        var next = new Button { Content = AppLanguage.Get("Common.Next"), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        var cancel = new Button { Content = AppLanguage.Get("Common.Cancel") };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { next, cancel } };
        var panel = new ScrollViewer
        {
            Content = new StackPanel
            {
                MaxWidth = 520,
                Padding = new Thickness(24),
                Spacing = 16,
                Children = { path, browse, status, actions },
            },
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetRow(panel, 1);
        path.Loaded += (_, _) => path.Focus(FocusState.Programmatic);
        browse.Click += async (_, _) =>
        {
            try
            {
                var picker = new Windows.Storage.Pickers.FolderPicker();
                picker.FileTypeFilter.Add("*");
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
                if (await picker.PickSingleFolderAsync() is { } folder) path.Text = folder.Path;
            }
            catch (Exception error) when (error is not OutOfMemoryException) { status.Text = AppLanguage.Get("Location.Invalid"); }
        };
        await using var startup = new MirrorPulseHostStartupCoordinator(options: new()
        {
            InstalledHostPath = Path.Combine(edition.InstallationDirectory, "host", "MirrorPulse.Host.exe")
        });
        var choice = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        next.Click += (_, _) => choice.TrySetResult(true);
        cancel.Click += (_, _) => choice.TrySetResult(false);
        Shell.Visibility = Visibility.Collapsed;
        Starting.Visibility = Visibility.Collapsed;
        WindowLayout.Children.Add(panel);
        try
        {
            while (await choice.Task.WaitAsync(_windowLifetime))
            {
                panel.IsEnabled = false;
                try
                {
                    await startup.SelectSyncDirectoryAsync(path.Text, _windowLifetime);
                    return true;
                }
                catch (Exception error) when (error is MirrorPulseControlException or ArgumentException)
                {
                    status.Text = AppLanguage.Get("Location.Invalid");
                    choice = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    panel.IsEnabled = true;
                    path.Focus(FocusState.Programmatic);
                }
            }
            return false;
        }
        finally
        {
            WindowLayout.Children.Remove(panel);
            Shell.Visibility = Visibility.Visible;
            Starting.Visibility = Visibility.Visible;
        }
    }
}
