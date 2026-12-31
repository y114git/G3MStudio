using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Media;
using G3MStudio.Core.Projects;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;
using G3MStudio.Theme;

namespace G3MStudio;

public sealed partial class SnapshotsWindow : Window
{
    private sealed record Entry(Snapshot Snapshot, string Label, int Changes);
    private sealed record History(IReadOnlyList<Entry> Entries, Snapshot Current, string Status);
    private readonly ProjectLink _link;
    private readonly Func<bool> _prepareRestore;
    private readonly Action _restored;
    private readonly TextBox _search = new TextBox { Name = "SnapshotSearch" }.Tr(TextBox.PlaceholderTextProperty, "snapshots.search").Labeled("snapshots.search");
    private readonly ListBox _entries = new ListBox { Name = "SnapshotList" }.Labeled("snapshots.title");
    private readonly ListBox _changes = new ListBox { Name = "SnapshotChanges", SelectionMode = SelectionMode.Multiple }.Labeled("snapshots.changes");
    private readonly ComboBox _against = new ComboBox { Name = "SnapshotAgainst" }.Labeled("snapshots.compare");
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _reason = new() { TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };
    private readonly Button _take, _rename, _delete, _refresh, _preview, _restore, _restoreAll;
    private History? _history;
    private IReadOnlyList<SnapshotChange> _diff = [];
    private bool _busy, _filling;
    private int _comparison;

    public SnapshotsWindow(ProjectLink link, Func<bool> prepareRestore, Action restored)
    {
        (_link, _prepareRestore, _restored) = (link, prepareRestore, restored);
        Title = Loc.Current["snapshots.title"];
        Width = 900;
        Height = 580;
        MinWidth = 550;
        MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _take = ButtonFor("snapshots.take", TakeAsync);
        _rename = ButtonFor("snapshots.rename", RenameAsync);
        _delete = ButtonFor("snapshots.delete", DeleteAsync);
        _refresh = ButtonFor("snapshots.refresh", () => LoadAsync());
        _preview = ButtonFor("snapshots.preview", PreviewAsync);
        _restore = ButtonFor("snapshots.restore", () => RestoreAsync(false));
        _restoreAll = ButtonFor("snapshots.restoreAll", () => RestoreAsync(true));
        _entries.ItemTemplate = new FuncDataTemplate<Entry>((entry, _) => Label(EntryText(entry)));
        _against.ItemTemplate = new FuncDataTemplate<Entry>((entry, _) => Label(EntryText(entry)));
        _changes.ItemTemplate = new FuncDataTemplate<SnapshotChange>((change, _) => Label(ChangeText(change)));
        var actions = new WrapPanel { LineSpacing = 4, ItemSpacing = 6, Children = { _preview, _restore, _restoreAll } };
        var lists = new Grid { ColumnDefinitions = new("2*,3*"), ColumnSpacing = 12 };
        lists.Children.Add(Panel(_search, _entries));
        var right = Panel(Label(Loc.Current["snapshots.compare"]), _against, actions, _reason, _changes);
        Grid.SetColumn(right, 1);
        lists.Children.Add(right);
        DialogFrame.Show(this, lists, [_take, _rename, _delete, _refresh, DialogFrame.Close(this, isDefault: false)], _status);
        _search.TextChanged += (_, _) => FillEntries();
        _entries.SelectionChanged += (_, _) => CompareAsync().Forget();
        _against.SelectionChanged += (_, _) => CompareAsync().Forget();
        _changes.SelectionChanged += (_, _) => UpdateActions();
        _changes.DoubleTapped += (_, _) => PreviewAsync().Forget();
        _link.Changed += UpdateActions;
        Closed += (_, _) => { _link.Changed -= UpdateActions; _comparison++; };
        Opened += (_, _) => LoadAsync().Forget();
        AddHandler(KeyDownEvent, OnKeys, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        UpdateActions();
    }

    private static DockPanel Panel(params Control[] items)
    {
        var panel = new DockPanel { VerticalSpacing = 8 };
        foreach (var top in items[..^1]) DockPanel.SetDock(top, Avalonia.Controls.Dock.Top);
        panel.Children.AddRange(items);
        return panel;
    }

    private static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static Button ButtonFor(string key, Func<Task> action)
    {
        var button = new Button { Name = "Snapshot" + key["snapshots.".Length..] };
        button.Tr(ContentControl.ContentProperty, key);
        button.Click += (_, _) => action().Forget();
        ToolTip.SetShowOnDisabled(button, true);
        return button;
    }

    private Entry? Selected => _entries.SelectedItem as Entry;
    private Snapshot? Comparison => (_against.SelectedItem as Entry)?.Snapshot;

    private static string EntryText(Entry? entry) => entry is null ? "" : entry.Snapshot.Id.Length == 0 ? entry.Label
        : Loc.Current.Format("snapshots.row", ("time", entry.Snapshot.Time.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture)),
            ("label", entry.Label), ("count", entry.Changes));

    private static string ChangeText(SnapshotChange? change) => change is null ? ""
        : Loc.Current.Format(change.Deletion is not null
            ? change.DeletedAfter ? "snapshots.removed" : "snapshots.added"
            : change.Before is null ? "snapshots.added" : change.After is null ? "snapshots.removed" : "snapshots.changed", ("path", change.Path));

    private static string SnapshotLabel(Snapshot snapshot) => snapshot is { Named: true, Label.Length: > 0 } ? snapshot.Label : snapshot.Label switch
    {
        "sync" => Loc.Current["snapshots.sync"],
        "merge" => Loc.Current["snapshots.merge"],
        "" => Loc.Current["snapshots.unnamed"],
        _ => snapshot.Label,
    };

    private Task LoadAsync(string? select = null) => RunAsync(() => FillAsync(select));

    private async Task FillAsync(string? select = null)
    {
        var previous = select ?? Selected?.Snapshot.Id;
        var against = Comparison?.Id;
        _status.Text = Loc.Current["snapshots.loading"];
        _history = await _link.WithSnapshotsAsync(store =>
        {
            var history = store.ProjectSnapshots(out var damaged);
            var current = _link.ReadSnapshotState(history);
            var entries = history.Reverse().Select(s => new Entry(s, SnapshotLabel(s), SnapshotStore.Differences(s, current).Count)).ToList();
            var status = Loc.Current.Format("snapshots.bytes", ("size", DeadResourcesWindow.Size(store.Bytes())));
            if (history.Count == 0) status += "  " + Loc.Current["snapshots.empty"];
            if (damaged.Count > 0) status += "  " + Loc.Current.Format("snapshots.damaged", ("count", damaged.Count), ("files", string.Join(", ", damaged)));
            return new History(entries, current, status);
        });
        if (!IsVisible) return;
        _filling = true;
        try
        {
            var current = new Entry(_history.Current, Loc.Current["snapshots.now"], 0);
            _against.ItemsSource = new[] { current }.Concat(_history.Entries).ToList();
            _against.SelectedItem = _history.Entries.FirstOrDefault(e => e.Snapshot.Id == against) ?? current;
            FillEntries(previous);
        }
        finally { _filling = false; }
        ShowStatus();
        await CompareAsync();
    }

    private void FillEntries(string? select = null)
    {
        if (_history is null) return;
        var previous = select ?? Selected?.Snapshot.Id;
        var query = _search.Text?.Trim() ?? "";
        var items = _history.Entries.Where(e => EntryText(e).Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
        _entries.ItemsSource = items;
        _entries.SelectedItem = items.FirstOrDefault(e => e.Snapshot.Id == previous) ?? items.FirstOrDefault();
        _search.SetValue(AutomationProperties.HelpTextProperty, items.Count == 0 ? Loc.Current["snapshots.noMatches"] : "");
        ShowStatus();
    }

    private void ShowStatus() =>
        _status.Text = _history is { Entries.Count: > 0 } && _entries.ItemCount == 0 ? _history.Status + "  " + Loc.Current["snapshots.noMatches"] : _history?.Status;

    private async Task CompareAsync()
    {
        if (_filling) return;
        var version = ++_comparison;
        _diff = [];
        _changes.ItemsSource = null;
        UpdateActions();
        if (Selected is not { } entry || Comparison is not { } against) return;
        var diff = await Task.Run(() => SnapshotStore.Differences(entry.Snapshot, against));
        if (version != _comparison) return;
        _diff = diff;
        _changes.ItemsSource = diff;
        _changes.SelectedIndex = diff.Count > 0 ? 0 : -1;
        UpdateActions();
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        UpdateActions();
        try { await action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException
            or System.Text.Json.JsonException or G3MLib.DataFile.Project.ProjectException)
        {
            _status.Text = Loc.Current.Format("snapshots.error", ("reason", e.Message));
        }
        finally
        {
            _busy = false;
            UpdateActions();
        }
    }

    private void UpdateActions()
    {
        var canRestore = !_busy && _link.CanRestoreSnapshots && Comparison?.Id.Length == 0;
        _take.IsEnabled = _refresh.IsEnabled = !_busy;
        _rename.IsEnabled = _delete.IsEnabled = !_busy && Selected is not null;
        _preview.IsEnabled = !_busy && _changes.SelectedItem is SnapshotChange { Deletion: null };
        _restore.IsEnabled = canRestore && _changes.SelectedItems is { Count: > 0 };
        _restoreAll.IsEnabled = canRestore && _diff.Count > 0;
        _reason.Text = _busy || Selected is null ? "" : Comparison?.Id.Length > 0 ? Loc.Current["snapshots.restoreCompare"]
            : !_link.CanRestoreSnapshots ? Loc.Current["snapshots.restoreBusy"]
            : _diff.Count == 0 ? Loc.Current["snapshots.noChanges"] : "";
        _reason.IsVisible = _reason.Text.Length > 0;
        ToolTip.SetTip(_restore, _reason.Text);
        ToolTip.SetTip(_restoreAll, _reason.Text);
    }

    private Task TakeAsync() => RunAsync(async () =>
    {
        if (await ProjectDialogs.AskTextAsync(this, Loc.Current["snapshots.take"], Loc.Current["snapshots.optionalName"], "", false) is not { } label) return;
        var snapshot = await _link.WithSnapshotsAsync(store => _link.TakeSnapshot(store, store.ProjectSnapshots(out _), label.Trim()));
        await FillAsync(snapshot.Id);
    });

    private Task RenameAsync() => RunAsync(async () =>
    {
        if (Selected is not { } entry || await ProjectDialogs.AskTextAsync(this, Loc.Current["snapshots.rename"],
                Loc.Current["snapshots.optionalName"], entry.Snapshot.Named ? entry.Label : "", false) is not { } label) return;
        await _link.WithSnapshotsAsync(store => { store.Rename(entry.Snapshot, label.Trim()); return true; });
        await FillAsync(entry.Snapshot.Id);
    });

    private Task DeleteAsync() => RunAsync(async () =>
    {
        if (Selected is not { } entry || !await ProjectDialogs.AskConfirmAsync(this, Loc.Current["snapshots.delete"],
                Loc.Current.Format("snapshots.deleteAsk", ("snapshot", EntryText(entry))))) return;
        await _link.WithSnapshotsAsync(store => { store.Delete(entry.Snapshot); return true; });
        await FillAsync();
    });

    private Task RestoreAsync(bool all) => RunAsync(async () =>
    {
        if (Selected is not { } entry || Comparison is not { Id.Length: 0 } current) return;
        var paths = all ? _diff : _changes.SelectedItems?.OfType<SnapshotChange>().ToArray() ?? [];
        if (paths.Count == 0 || !_prepareRestore()) return;
        // The window behind lists them all; the question stays readable when hundreds changed.
        const int shown = 12;
        var list = string.Join('\n', paths.Take(shown).Select(ChangeText));
        if (paths.Count > shown) list += "\n" + Loc.Current.Format("rename.more", ("count", paths.Count - shown));
        if (!await ProjectDialogs.AskConfirmAsync(this, Loc.Current["snapshots.restore"],
                Loc.Current.Format("snapshots.restoreAsk", ("paths", list)))) return;
        if (!_prepareRestore()) return;
        await _link.RestoreSnapshotAsync(entry.Snapshot, current, paths, Loc.Current["snapshots.undo"]);
        if (IsVisible) Close();
        _restored();
    });

    private void OnKeys(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && _search.IsFocused && Selected is not null) { _entries.Focus(); e.Handled = true; }
        else if (e.Key == Key.F5 && _refresh.IsEnabled) { LoadAsync().Forget(); e.Handled = true; }
        else if (e.Key == Key.Delete && _entries.IsKeyboardFocusWithin && _delete.IsEnabled) { DeleteAsync().Forget(); e.Handled = true; }
        else if (e.Key == Key.Enter && _entries.IsKeyboardFocusWithin) { _changes.Focus(); e.Handled = true; }
        else if (e.Key == Key.Enter && _changes.IsKeyboardFocusWithin && _preview.IsEnabled) { PreviewAsync().Forget(); e.Handled = true; }
    }
}
