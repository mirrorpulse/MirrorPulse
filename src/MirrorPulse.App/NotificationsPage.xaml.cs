using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MirrorPulse.Control.Contracts;
using MirrorPulse.Core.Conflicts;

namespace MirrorPulse.App;

public sealed partial class NotificationsPage : Page
{
    private readonly Stack<string?> _history = new();
    private IReadOnlyList<MirrorPulseControlConflict> _page = [];
    private MirrorPulseControlConflict[] _visible = [];
    private MirrorPulseControlConflict? _selected;
    private ConflictResolveArguments? _unconfirmed;
    private string? _cursor, _next;
    private Guid? _target, _operation;
    private int _generation;
    private bool _busy, _polling;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };

    public NotificationsPage()
    {
        InitializeComponent();
        OptionalContent.Track(Detail, Message);
        Loaded += async (_, _) => await LoadAsync(null, _target);
        Unloaded += (_, _) => { _generation++; _timer.Stop(); };
        _timer.Tick += async (_, _) =>
        {
            if (_polling || _busy || _target is not { } id) return;
            _polling = true;
            try { await ShowAsync(id); }
            finally { _polling = false; }
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (Guid.TryParse(e.Parameter as string, out var id)) _target = id;
    }

    private async void History_Toggled(object sender, RoutedEventArgs args)
    {
        if (!IsLoaded || _busy) return;
        _history.Clear();
        _operation = _target = null;
        _next = _cursor = null;
        _page = [];
        FilterPage();
        Previous.IsEnabled = Next.IsEnabled = false;
        await LoadAsync(null, null);
    }

    private async void Refresh_Click(object sender, RoutedEventArgs args) => await LoadAsync(_cursor, _target);
    private async void Next_Click(object sender, RoutedEventArgs args)
    {
        if (_next is null || _busy) return;
        _history.Push(_cursor);
        await LoadAsync(_next, null);
    }

    private async void Previous_Click(object sender, RoutedEventArgs args)
    {
        if (!_busy && _history.TryPop(out var cursor)) await LoadAsync(cursor, null);
    }

    private async Task LoadAsync(string? cursor, Guid? target)
    {
        if (_busy) return;
        ShowHistory.IsEnabled = false;
        _timer.Stop();
        int generation = ++_generation;
        _busy = true;
        Actions.Visibility = Visibility.Collapsed;
        ConflictDetails.Visibility = Visibility.Collapsed;
        Snooze.IsEnabled = false;
        try
        {
            var page = await AppControl.Client.QueryConflictsAsync(new(40, cursor, History: ShowHistory.IsOn));
            if (generation != _generation) return;
            _page = page.Items;
            _cursor = cursor;
            _next = page.NextCursor;
            Previous.IsEnabled = _history.Count > 0;
            Next.IsEnabled = _next is not null;
            _target = target;
            FilterPage();
            Message.Text = "";
        }
        catch (Exception)
        {
            Message.Text = AppLanguage.Get("Conflict.LoadFailed");
            return;
        }
        finally { _busy = false; ShowHistory.IsEnabled = true; }
        if (target.HasValue) await ShowAsync(target.Value);
    }

    private void Filter_Changed(object sender, TextChangedEventArgs args)
    {
        if (NotificationsList is not null && !_busy) FilterPage();
    }

    private static string RowLabel(MirrorPulseControlConflict row) =>
        $"{MachineText(DisplayPath(row.RelativePath))}   |   {row.RootLabel ?? MachineText(row.InstanceId)}   |   " +
                $"{ConflictChoiceText.DescribeSource(row.Source, AppLanguage.Text)}   |   {ConflictChoiceText.DescribeKind(row.Reason, AppLanguage.Text)}" +
                (row.Operation is null ? "" : $"   |   {ActionLabel(row.OperationAction ?? "")}   {ConflictChoiceText.DescribeStatus(row, AppLanguage.Text)}");

    private void FilterPage()
    {
        _visible = _page.Where(row => $"{DisplayPath(row.RelativePath)} {row.InstanceId} {row.RootLabel} {row.Source} {row.Reason}"
            .Contains(DisplayPath(Filter.Text.Trim()), StringComparison.OrdinalIgnoreCase)).ToArray();
        // Multiple observations of the same path can have identical captions.
        // Give each row its own container and automation peer even in that case.
        NotificationsList.ItemsSource = _visible.Select(row =>
        {
            var label = RowLabel(row);
            var item = new ListViewItem { Content = label };
            AutomationProperties.SetAutomationId(item, "ConflictRow." + row.ConflictId);
            AutomationProperties.SetName(item, label + "   " + MachineText(row.ConflictId));
            return item;
        }).ToArray();
        CountText.Text = AppLanguage.Format("Conflict.Count", _visible.Length, _page.Count);
        ConflictDetails.Visibility = Visibility.Visible;
        if (_target is null)
        {
            _selected = null;
            Detail.Text = "";
            Reminders.Visibility = Visibility.Collapsed;
            SelectionTitle.Text = AppLanguage.Get(_visible.Length > 0 ? "Conflict.Select"
                : _page.Count > 0 ? "Conflict.NoMatches"
                : ShowHistory.IsOn ? "Conflict.NoHistory" : "Conflict.NoPending");
            Cancel.Visibility = Visibility.Collapsed;
        }
    }

    private async void Selected_Changed(object sender, SelectionChangedEventArgs args)
    {
        int index = NotificationsList.SelectedIndex;
        if (_busy || index < 0 || index >= _visible.Length) return;
        _operation = _visible[index].Operation?.CommandId;
        await ShowAsync(Guid.Parse(_visible[index].ConflictId));
    }

    private async Task ShowAsync(Guid id)
    {
        ConflictDetails.Visibility = Visibility.Visible;
        Reminders.Visibility = Visibility.Collapsed;
        int generation = ++_generation;
        _target = id;
        _selected = null;
        Actions.Visibility = Cancel.Visibility = Visibility.Collapsed;
        Snooze.IsEnabled = false;
        try
        {
            var response = await AppControl.Client.QueryConflictsAsync(new(1, null, id, OperationId: _operation));
            if (generation != _generation) return;
            var row = response.Items.SingleOrDefault();
            if (row is null || row.ConflictId != id.ToString("D") || _operation is not null && row.Operation?.CommandId != _operation)
            {
                _timer.Stop();
                SelectionTitle.Text = AppLanguage.Get("Conflict.Missing");
                Detail.Text = MachineText(id.ToString("D"));
                return;
            }
            // Both the command callback and the timer read detail by ID. That
            // endpoint can return a historical snapshot after the pending row is
            // gone. Requery the page so its cursor, count and next row agree.
            if (!ShowHistory.IsOn && row.Status != "Pending" &&
                _page.Any(item => item.ConflictId == row.ConflictId))
            {
                var page = await AppControl.Client.QueryConflictsAsync(new(40, _cursor, History: false));
                if (generation != _generation) return;
                _page = page.Items;
                _next = page.NextCursor;
                Next.IsEnabled = _next is not null;
                FilterPage();
            }
            _selected = row;
            bool canRemind = _operation is null && row.Status == "Pending";
            Snooze.Visibility = canRemind ? Visibility.Visible : Visibility.Collapsed;
            Reminders.Visibility = canRemind || row.CanCancel ? Visibility.Visible : Visibility.Collapsed;
            int selectedIndex = NotificationsList.SelectedIndex;
            if (_operation is { } operationId && NotificationsList.SelectedItem is ListViewItem historyItem &&
                selectedIndex >= 0 && selectedIndex < _visible.Length &&
                _visible[selectedIndex].Operation?.CommandId == operationId)
            {
                var label = RowLabel(row);
                if (!Equals(historyItem.Content, label))
                {
                    historyItem.Content = label;
                    AutomationProperties.SetName(historyItem, label + "   " + MachineText(row.ConflictId));
                }
            }
            SelectionTitle.Text = MachineText(DisplayPath(row.RelativePath));
            Detail.Text = $"{row.RootLabel}   {MachineText(row.InstanceId)}\n{MachineText(row.ConflictId)}\n" +
                $"{ConflictChoiceText.DescribeSource(row.Source, AppLanguage.Text)}   {ConflictChoiceText.DescribeKind(row.Reason, AppLanguage.Text)}   " +
                $"{ConflictChoiceText.DescribeStatus(row, AppLanguage.Text)}\n" + Revisions(row);
            foreach (string reason in ConflictChoiceText.DescribeUnavailable(row, AppLanguage.Text))
                Detail.Text += $"\n{reason}";
            foreach (var copy in row.Copies ?? [])
                Detail.Text += "\n" + AppLanguage.Format("Conflict.CopyDetails", SideLabel(copy.Side),
                    MachineText(copy.Path), copy.Length, MachineText(copy.Sha256));
            if (row.Operation is { } command)
            {
                Detail.Text += $"\n{ActionLabel(row.OperationAction ?? "")}   {MachineText(command.CommandId.ToString("D"))}   " +
                    $"{ControlMessageText.DescribeOperationState(command.State, AppLanguage.Text)}   {(command.ErrorCode is { } code ? ConflictChoiceText.Explain(code, AppLanguage.Text) : "")}";
                if (command.PreservedPath is not null) Detail.Text += "\n" +
                    AppLanguage.Format("Conflict.SavedTo", MachineText(command.PreservedPath));
                if (command.CommandId == _unconfirmed?.CommandId) _unconfirmed = null;
            }
            if (row.Operation?.State == "pending") _timer.Start();
            else _timer.Stop();
            Cancel.Visibility = row.CanCancel ? Visibility.Visible : Visibility.Collapsed;
            Snooze.IsEnabled = !row.Snoozed && row.Status == "Pending";
            Snooze.Content = AppLanguage.Get(row.Snoozed ? "Conflict.ReminderScheduled" : "Conflict.Remind");
            var choices = ConflictChoiceText.AvailableActions(row).Select(code =>
            {
                var item = new ComboBoxItem { Tag = code, Content = ActionLabel(code) };
                AutomationProperties.SetAutomationId(item, "ConflictChoice." + code);
                return item;
            }).ToArray();
            Choice.ItemsSource = choices;
            Choice.SelectedIndex = -1;
            Apply.IsEnabled = false;
            Destination.Text = "";
            var sides = (row.PreservedSides ?? []).Select(code => new ComboBoxItem { Tag = code, Content = SideLabel(code) }).ToArray();
            ArchiveSide.ItemsSource = sides;
            ArchiveSide.SelectedItem = sides.FirstOrDefault(option => string.Equals((string)option.Tag, row.PreservedSide, StringComparison.Ordinal));
            Destination.Header = AppLanguage.Get(row.DirectoryArchive ? "Conflict.ArchiveDirectory" : "Conflict.ArchiveFile");
            Actions.Visibility = choices.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception)
        {
            if (generation == _generation) Message.Text = AppLanguage.Get("Conflict.ReadFailed");
        }
    }

    private void Choice_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (Apply is null || Destination is null) return;
        string? code = SelectedCode(Choice);
        Apply.IsEnabled = code is not null;
        Destination.Visibility = code == "KeepBoth" ? Visibility.Visible : Visibility.Collapsed;
        ArchiveSide.Visibility = _selected?.DirectoryArchive == true ? Visibility.Collapsed : Destination.Visibility;
    }

    private async void Apply_Click(object sender, RoutedEventArgs args)
    {
        if (_busy || _selected is not { } row || SelectedCode(Choice) is not { } selected ||
            !ConflictChoiceText.AvailableActions(row).Contains(selected) ||
            !Enum.TryParse<MirrorPulseConflictAction>(selected, out var action)) return;
        int generation = _generation;
        var id = Guid.Parse(row.ConflictId);
        bool both = action == MirrorPulseConflictAction.KeepBoth;
        var request = new ConflictResolveArguments(id, action, both && Destination.Text.Length > 0 ? Destination.Text : null,
            Guid.NewGuid(), both && Enum.TryParse<MirrorPulseConflictPreservedSide>(SelectedCode(ArchiveSide) ?? row.PreservedSide, out var side) ? side : null)
        { ExpectedSnapshot = row.Snapshot };
        await RunAsync(id, async () =>
        {
            var summary = new TextBlock
            {
                Text = $"{row.RootLabel}\n{MachineText(DisplayPath(row.RelativePath))}\n{Revisions(row)}\n" + ConfirmationText(action, row, request),
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true
            };
            AutomationProperties.SetAutomationId(summary, "ConflictConfirmation");
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = AppLanguage.Format("Conflict.ConfirmTitle", ActionLabel(action.ToString())),
                Content = summary,
                PrimaryButtonText = AppLanguage.Get("Conflict.Apply"),
                CloseButtonText = AppLanguage.Get("Common.Cancel"),
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || !IsLoaded ||
                generation != _generation || !ReferenceEquals(row, _selected)) return;
            if (action is MirrorPulseConflictAction.DeleteLocal or MirrorPulseConflictAction.DeleteRemote)
                request = request with { ConfirmedDeletion = true };
            if (_unconfirmed is { } prior && (prior with { CommandId = request.CommandId }) == request) request = prior;
            _unconfirmed = request;
            var result = await AppControl.Client.ResolveConflictAsync(request);
            if (result.ConflictCommand is not { } command || command.CommandId != request.CommandId || command.ConflictId != id)
                throw new InvalidDataException();
            Message.Text = $"{MachineText(command.CommandId.ToString("D"))}   {ControlMessageText.DescribeOperationState(command.State, AppLanguage.Text)}   " +
                (command.ErrorCode is { } code ? ConflictChoiceText.Explain(code, AppLanguage.Text) : "");
            _unconfirmed = null;
        });
    }

    private async void Snooze_Click(object sender, RoutedEventArgs args)
    {
        if (_target is { } id) await RunAsync(id, async () => { await AppControl.Client.SnoozeConflictAsync(id); });
    }

    private async void Cancel_Click(object sender, RoutedEventArgs args)
    {
        if (_selected?.Operation is { } command)
            await RunAsync(command.ConflictId, async () => { await AppControl.Client.CancelOperationAsync(command.CommandId.ToString("D")); });
    }

    private async Task RunAsync(Guid id, Func<Task> operation)
    {
        if (_busy) return;
        _busy = true;
        _timer.Stop();
        ShowHistory.IsEnabled = NotificationsList.IsEnabled = false;
        try { await operation(); }
        catch (Exception)
        {
            Message.Text = _unconfirmed?.CommandId is { } pendingId ?
                AppLanguage.Format("Conflict.CheckOperation", MachineText(pendingId.ToString("D"))) :
                AppLanguage.Get("Conflict.UnknownOutcome");
        }
        finally { _busy = false; ShowHistory.IsEnabled = NotificationsList.IsEnabled = true; }
        if (IsLoaded && _target == id) await ShowAsync(id);
    }

    private static string ConfirmationText(MirrorPulseConflictAction action, MirrorPulseControlConflict row,
        ConflictResolveArguments request) => ConflictChoiceText.UploadConsequence(action.ToString(), AppLanguage.Text) ?? action switch
        {
            MirrorPulseConflictAction.KeepBoth when row.DirectoryArchive => AppLanguage.Get("Conflict.ConfirmArchiveDirectory"),
            MirrorPulseConflictAction.KeepBoth when request.PreservedSide is { } side =>
                AppLanguage.Format("Conflict.ConfirmArchiveSide", SideLabel(side.ToString())),
            _ => AppLanguage.Get("Conflict.ConfirmReplace"),
        };

    private static string? SelectedCode(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string;

    private static string Revisions(MirrorPulseControlConflict row) => ConflictChoiceText.Revisions(row, AppLanguage.Text);

    private static string ActionLabel(string code) =>
        ConflictChoiceText.DescribeAction(code, AppLanguage.Text);

    private static string SideLabel(string code) => ConflictChoiceText.DescribeSide(code, AppLanguage.Text);

    private static string DisplayPath(string path) => path.Replace('/', '\\');

    private static string MachineText(string value) => AppLanguage.Text.LeftToRight(value);
}
