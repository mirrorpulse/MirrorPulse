using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MirrorPulse.Control.Client;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Core;
using MirrorPulse.Core.Contracts;
using MirrorPulse.Core.Host;
using XamlControl = Microsoft.UI.Xaml.Controls.Control;

namespace MirrorPulse.App;

/// <summary>Collects non-secret Worker settings and stores secrets through the owner Host.</summary>
public sealed partial class InstanceConfigurationPage : Page
{
    private MirrorPulseControlInstallation? _installation;
    private MirrorPulseControlInstance? _instance;
    private readonly Dictionary<string, TextBox> _rootLabels = new(StringComparer.Ordinal);
    private readonly List<(AdapterConfigurationField Field, XamlControl Input)> _configurationInputs = [];
    private FirstDeployment? _firstDeployment;
    private InstanceId? _createdId;

    public InstanceConfigurationPage()
    {
        InitializeComponent();
        OptionalContent.Track(ConfigurationStatusBar);
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _configurationPageActive = true;
        _firstDeployment = e.Parameter as FirstDeployment;
        try
        {
            MirrorPulseControlTopology topology = await AppControl.Client.GetAdapterTopologyAsync();
            if (!_configurationPageActive) return;
            if (_firstDeployment is not null && topology.Instances.Count != 0)
            {
                Frame.Navigate(typeof(QuickStartPage));
                return;
            }
            if (ProductInfo.Edition.DirectAdapterId is not null)
                _instance = topology.Instances.SingleOrDefault();
            else if (e.Parameter is InstanceId instanceId)
                _instance = topology.Instances.SingleOrDefault(item => item.InstanceId == instanceId.ToString())
                    ?? throw new FormInputException("Form.InstanceUnavailable");
            string installId = _instance?.InstallId ?? _firstDeployment?.InstallId ?? ResolveInstallationId(topology, e.Parameter);
            _installation = topology.Installations.SingleOrDefault(item => item.InstallId == installId)
                ?? throw new FormInputException("Form.InstallationUnavailable");
            MirrorPulseControlAdapterForm form = _installation.Form
                ?? throw new FormInputException("Form.NoSettings");

            string adapterId = _installation.AdapterId;
            bool isLocal = adapterId == "com.mirrorpulse.adapter.local";
            bool isSmb = adapterId == "com.mirrorpulse.adapter.smb";
            bool isWebDav = adapterId == "com.mirrorpulse.adapter.webdav";
            bool showCredentialInputs = !isLocal && !isSmb;
            bool hasOfficialSource = isLocal || isSmb || isWebDav;
            AdapterNameText.Text = adapterId + " · " + _installation.Version;
            AdapterLabelTextBox.Text = _instance?.DisplayName ?? form.Presentation?.Title ?? form.Title;
            SourcePathTextBox.Header = AppLanguage.Get(isLocal ? "Form.LocalSource" : isSmb ? "Form.SmbSource" : "Form.ServerSource");
            SourcePathTextBox.PlaceholderText = isLocal ? @"C:\Users\You\Documents" : isSmb
                ? @"\\server\share" : "https://server.example/path/";
            SourcePathTextBox.Visibility = hasOfficialSource ? Visibility.Visible : Visibility.Collapsed;
            UsernameTextBox.Visibility = showCredentialInputs ? Visibility.Visible : Visibility.Collapsed;
            SecretBox.Visibility = showCredentialInputs ? Visibility.Visible : Visibility.Collapsed;
            SecretHintText.Visibility = showCredentialInputs ? Visibility.Visible : Visibility.Collapsed;
            SecretHintText.Text = AppLanguage.Get("Form.OptionalSecret");

            if (form.Presentation is not null)
            {
                SourcePathTextBox.Visibility = Visibility.Collapsed;
                UsernameTextBox.Visibility = Visibility.Collapsed;
                SecretBox.Visibility = Visibility.Collapsed;
                SecretHintText.Visibility = Visibility.Collapsed;
                AdditionalConfigurationTextBox.Visibility = Visibility.Collapsed;
                LoadSignedForm(form, _installation.InstallationDirectory);
            }
            else if (form.ConfigurationFields.Count > 0)
            {
                SourcePathTextBox.Visibility = Visibility.Collapsed;
                UsernameTextBox.Visibility = Visibility.Collapsed;
                SecretBox.Visibility = Visibility.Collapsed;
                SecretHintText.Visibility = Visibility.Collapsed;
                AdditionalConfigurationTextBox.Visibility = Visibility.Collapsed;
                foreach (AdapterConfigurationField field in form.ConfigurationFields)
                {
                    XamlControl input = field.Kind switch
                    {
                        AdapterConfigurationFieldKind.Choice => new ComboBox
                        {
                            Header = field.Label,
                            ItemsSource = field.Options.ToArray(),
                            SelectedItem = field.DefaultValue,
                        },
                        AdapterConfigurationFieldKind.Toggle => new ToggleSwitch
                        {
                            Header = field.Label,
                            OnContent = AppLanguage.Get("Switch.On"),
                            OffContent = AppLanguage.Get("Switch.Off"),
                            IsOn = bool.TryParse(field.DefaultValue, out bool enabled) && enabled,
                        },
                        AdapterConfigurationFieldKind.Secret => new PasswordBox
                        {
                            Header = field.Label,
                        },
                        _ => new TextBox
                        {
                            Header = field.Label,
                            Text = field.DefaultValue ?? string.Empty,
                        },
                    };
                    _configurationInputs.Add((field, input));
                    ConfigurationFieldsPanel.Children.Add(input);
                }
            }

            HashSet<string> usedLabels = topology.Roots.Select(root => root.Label)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (MirrorPulseControlAdapterRootDefinition definition in form.RootDefinitions)
            {
                var currentRoot = topology.Roots.SingleOrDefault(root => root.InstanceId == _instance?.InstanceId &&
                    root.UniquenessKey == definition.Key);
                string suggested = currentRoot?.Label ?? definition.DirectoryName;
                for (int suffix = 2; currentRoot is null && usedLabels.Contains(suggested); suffix++)
                {
                    suggested = $"{definition.DirectoryName} {suffix}";
                }

                usedLabels.Add(suggested);
                var box = new TextBox { Header = AppLanguage.Format("Form.FolderName", definition.Label), Text = suggested };
                AutomationProperties.SetAutomationId(box, $"AdapterRoot.{definition.Key}");
                _rootLabels.Add(definition.Key, box);
                RootLabelsPanel.Children.Add(box);
                if (currentRoot is not null) AddFolderRename(currentRoot, box);
            }

            if (_instance is not null)
            {
                StartWithMirrorPulseToggle.Visibility = Visibility.Collapsed;
                CreateButton.Content = AppLanguage.Get("Form.Save");
            }
            if (_firstDeployment is not null && _rootLabels.Values.SingleOrDefault() is { } label)
            {
                string? root = (await AppControl.Client.GetSettingsAsync()).SyncRootPath;
                if (!_configurationPageActive) return;
                if (root is not null)
                {
                    label.TextChanged += (_, _) => PreviewFirstFolder(root, label.Text.Trim());
                    PreviewFirstFolder(root, label.Text.Trim());
                }
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (_configurationPageActive)
            {
                ShowError(DescribeFormError(error));
                CreateButton.IsEnabled = false;
            }
        }
    }

    private void PreviewFirstFolder(string root, string name)
    {
        string? path = RootRegistration.IsSafeDirectoryName(name) ? Path.Combine(root, name) : null;
        FirstFolderPreview.Text = path ?? string.Empty;
        AutomationProperties.SetName(FirstFolderPreview, FirstFolderPreview.Text);
        FirstFolderPreview.Visibility = path is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    private readonly Dictionary<string, string> _savedLabels = new(StringComparer.Ordinal);

    private void AddFolderRename(MirrorPulseControlRoot root, TextBox box)
    {
        _savedLabels[root.UniquenessKey] = root.Label;
        var apply = new Button { Content = AppLanguage.Get("Form.RenameNow"), IsEnabled = false };
        AutomationProperties.SetAutomationId(apply, "AdapterRename." + root.UniquenessKey);
        box.TextChanged += (_, _) => apply.IsEnabled = box.Text.Trim().Length > 0 &&
            box.Text.Trim() != _savedLabels[root.UniquenessKey];
        apply.Click += async (_, _) =>
        {
            string target = box.Text.Trim();
            IsEnabled = false;
            try
            {
                var status = (await AppControl.Client.GetRootsAsync()).Single(item => item.Root.RootId == root.RootId);
                if (status.Root.DirectoryName != _savedLabels[root.UniquenessKey])
                    throw new FormInputException("Form.RenameChanged");
                var pending = status.PendingRename;
                if (pending is not null && pending.TargetName != target)
                    throw new FormInputException("Form.RenamePending", pending.TargetName);
                string operation = pending?.OperationId ?? (await AppControl.Client.PrepareRootRenameAsync(
                    Guid.Parse(root.RootId), target)).OperationId;
                var result = await AppControl.Client.ExecuteRootRenameAsync(Guid.Parse(operation));
                if (result.Phase != "Completed" || !result.CurrentTreeAudited || result.RootId != root.RootId ||
                    result.CurrentDirectoryName != target)
                    throw new FormInputException("Form.RenameRecovery");
                _savedLabels[root.UniquenessKey] = target;
                box.Text = target;
                apply.IsEnabled = false;
                ConfigurationStatusBar.Severity = InfoBarSeverity.Success;
                ConfigurationStatusBar.Message = AppLanguage.Get("Form.Renamed");
                AutomationProperties.SetName(ConfigurationStatusBar, ConfigurationStatusBar.Message);
                ConfigurationStatusBar.IsOpen = true;
                LiveRegion.Announce(ConfigurationStatusBar);
            }
            catch (Exception error) when (error is not OutOfMemoryException) { ShowError(DescribeFormError(error)); }
            finally { IsEnabled = true; }
        };
        RootLabelsPanel.Children.Add(apply);
    }

    protected override async void OnNavigatedFrom(NavigationEventArgs e)
    {
        _configurationPageActive = false;
        AdapterAuthorizationStatus[] abandoned = _authorizations.Values.Where(IsActiveAuthorization).ToArray();
        _authorizations.Clear();
        base.OnNavigatedFrom(e);
        foreach (AdapterAuthorizationStatus authorization in abandoned)
            await CancelAbandonedAuthorizationAsync(authorization);
    }

    private async void CreateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_installation is null || _authorizationRequestRunning)
        {
            return;
        }

        CreateButton.IsEnabled = false;
        try
        {
            if (_savedLabels.Any(label => _rootLabels[label.Key].Text.Trim() != label.Value))
                throw new FormInputException("Error.ProtectedRename");
            if (_firstDeployment is not null &&
                _rootLabels.Values.FirstOrDefault(box => !RootRegistration.IsSafeDirectoryName(box.Text.Trim())) is { } invalidFolder)
            {
                FocusFieldError(invalidFolder, "Form.SetupInvalidFolder");
                return;
            }

            if (_installation.Form?.Presentation is not null)
            {
                if (_requiredText.FirstOrDefault(input => string.IsNullOrWhiteSpace(input.Text)) is { } missing)
                {
                    FocusFieldError(missing, "Form.Required");
                    return;
                }
                await SaveSignedFormAsync();
                ReturnToStorage();
                return;
            }

            string adapterId = _installation.AdapterId;
            bool usesManifestForm = _configurationInputs.Count > 0;
            string? sourceKey = usesManifestForm ? null : adapterId switch
            {
                "com.mirrorpulse.adapter.local" => "sourceDirectory",
                "com.mirrorpulse.adapter.smb" => "networkPath",
                "com.mirrorpulse.adapter.webdav" => "endpoint",
                _ => null,
            };
            string source = SourcePathTextBox.Text.Trim();
            if (sourceKey is not null && source.Length == 0)
            {
                FocusFieldError(SourcePathTextBox, "Form.Required");
                return;
            }

            if (!usesManifestForm && adapterId == "com.mirrorpulse.adapter.local" &&
                !Directory.Exists(source))
            {
                FocusFieldError(SourcePathTextBox, "Form.LocalSourceMissing");
                return;
            }

            var configuration = AdditionalConfigurationTextBox.Visibility != Visibility.Visible ||
                string.IsNullOrWhiteSpace(AdditionalConfigurationTextBox.Text)
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : JsonSerializer.Deserialize<Dictionary<string, string>>(
                    AdditionalConfigurationTextBox.Text) ?? throw new FormInputException("Form.SettingsJson");
            if (configuration.ContainsKey("credentialReference"))
            {
                throw new FormInputException("Form.ManagedCredential");
            }

            if (sourceKey is not null)
            {
                configuration[sourceKey] = source;
            }
            if (UsernameTextBox.Visibility == Visibility.Visible)
            {
                string username = UsernameTextBox.Text.Trim();
                if (username.Length > 0)
                {
                    configuration["username"] = username;
                }
            }

            string? secret = SecretBox.Visibility == Visibility.Visible ? SecretBox.Password : null;
            foreach ((AdapterConfigurationField field, XamlControl input) in _configurationInputs)
            {
                if (input is PasswordBox password)
                {
                    secret = password.Password;
                }
                else
                {
                    string? value = input switch
                    {
                        TextBox box => box.Text.Trim(),
                        ComboBox combo => combo.SelectedItem as string,
                        ToggleSwitch toggle => toggle.IsOn ? "true" : "false",
                        _ => null,
                    };
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        configuration[field.Key] = value;
                    }
                }
            }

            var rootLabels = _rootLabels.ToDictionary(item => item.Key,
                item => item.Value.Text.Trim(), StringComparer.Ordinal);
            var request = new InstanceCreateArguments(
                _installation.InstallId, AdapterLabelTextBox.Text.Trim(),
                configuration, rootLabels, secret, StartWithMirrorPulseToggle.IsOn, FirstDeploymentOnly: _firstDeployment is not null);
            MirrorPulseAppStatusResponse result = await AppControl.Client.CreateInstanceAsync(request);
            if (string.IsNullOrWhiteSpace(result.CreatedInstanceId))
            {
                throw new FormInputException("Form.NewDeploymentUnknown");
            }
            _createdId = InstanceId.Parse(result.CreatedInstanceId);

            SecretBox.Password = string.Empty;
            foreach ((_, XamlControl input) in _configurationInputs)
            {
                if (input is PasswordBox password)
                {
                    password.Password = string.Empty;
                }
            }
            ReturnToStorage();
        }
        catch (MirrorPulseControlException failure) when (_firstDeployment is not null &&
            failure.Error.Code == MirrorPulseControlErrorCodes.FirstDeploymentAlreadyExists)
        {
            if (_configurationPageActive) Frame.Navigate(typeof(QuickStartPage));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (_configurationPageActive)
            {
                ShowError(DescribeFormError(error));
                CreateButton.IsEnabled = true;
            }
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) =>
        ReturnToStorage();

    private static string ResolveInstallationId(MirrorPulseControlTopology topology, object? parameter)
    {
        if (ProductInfo.Edition.DirectAdapterId is not { } adapterId)
            return InstallId.Parse(parameter as string ?? string.Empty).ToString();

        return topology.Installations.Where(item => item.AdapterId == adapterId.Value && item.IsSigned)
            .OrderByDescending(item => AdapterPackageVersion.Parse(item.Version))
            .FirstOrDefault()?.InstallId ?? throw new FormInputException("Form.InstallationUnavailable");
    }

    private void ReturnToStorage()
    {
        if (!_configurationPageActive) return;
        if (_firstDeployment is not null)
        {
            Frame.Navigate(typeof(QuickStartPage), _createdId);
            return;
        }
        Frame.Navigate(ProductInfo.Edition.DirectAdapterId is null ? typeof(InstalledAdaptersPage) : typeof(SyncStatusPage));
    }

    private void FocusFieldError(XamlControl field, string key)
    {
        string message = AppLanguage.Get(key);
        AutomationProperties.SetHelpText(field, message);
        ShowError(message);
        field.Focus(FocusState.Programmatic);
        CreateButton.IsEnabled = true;
    }

    private static string DescribeFormError(Exception error) => error switch
    {
        MirrorPulseControlException failure => ControlMessageText.Describe(failure.Error.Code, AppLanguage.Text),
        FormInputException failure => AppLanguage.Format(failure.Key, failure.Arguments),
        JsonException => AppLanguage.Get("Form.SettingsJson"),
        _ => AppLanguage.Get("Error.General"),
    };

    private sealed class FormInputException(string key, params object[] arguments) : Exception(key)
    {
        public string Key { get; } = key;
        public object[] Arguments { get; } = arguments;
    }

    private void ShowError(string message)
    {
        ConfigurationStatusBar.Severity = InfoBarSeverity.Error;
        ConfigurationStatusBar.Message = message;
        AutomationProperties.SetName(ConfigurationStatusBar, message);
        ConfigurationStatusBar.IsOpen = true;
        LiveRegion.Announce(ConfigurationStatusBar);
        ConfigurationStatusBar.StartBringIntoView();
    }
}
