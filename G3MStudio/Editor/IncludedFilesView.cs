using Avalonia.VisualTree;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using G3MLib.DataFile;
using G3MStudio.Core.Notifications;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;
using G3MStudio.Theme;

namespace G3MStudio.Editor;

/// <summary>
/// The loose files next to the data file: list with a filter, and Add, Replace, Export, Rename and Delete. Changes go straight to the game folder and are not on the undo stack;
/// a rename or delete of a file that a sound or string names asks first (the usual risky action prompt).
/// </summary>
public sealed class IncludedFilesView : Grid
{
    private readonly Workspace _workspace;
    private readonly IncludedFiles _files;
    private readonly Func<RiskyRefusalException, string, Task<bool>> _askRisky;
    private readonly Action<NotificationLevel, string> _notify;
    private readonly TextBlock _summary = new() { Name = "IncludedSummary", Classes = { "muted" }, [HelpText.KindProperty] = HelpKind.Detail };
    private readonly TextBox _filter = new() { Name = "IncludedFilter", PlaceholderText = Loc.Current["included.filter"], MinWidth = 200 };
    private readonly ListBox _list = new() { Name = "IncludedList", Classes = { "striped" } };
    private IncludedScan _scan = new([], false);

    public IncludedFilesView(Workspace workspace, UserData home, Func<RiskyRefusalException, string, Task<bool>> askRisky, Action<NotificationLevel, string> notify, Action<string>? editImage = null, Func<string, bool>? edit = null)
        : this(workspace, new IncludedFiles(workspace.Path, home) { Archive = workspace.Archive }, askRisky, notify, editImage, edit)
    {
    }

    private IncludedFilesView(Workspace workspace, IncludedFiles files, Func<RiskyRefusalException, string, Task<bool>> askRisky, Action<NotificationLevel, string> notify, Action<string>? editImage = null, Func<string, bool>? edit = null)
    {
        Name = "IncludedFilesView";
        RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,*");
        Margin = new Thickness(8); // keeps the path line off the tab border
        _workspace = workspace;
        _files = files;
        _askRisky = askRisky;
        _notify = notify;
        Button Make(string name, string key, Func<IncludedFile?, Task> act, bool needsSelection = true)
        {
            var button = new Button { Name = name, Content = Loc.Current[key] };
            if (needsSelection) _gates[button] = file => file is null ? "why.selectFile" : null;
            button.Click += async (_, _) =>
            {
                var selected = _list.SelectedItem as IncludedFile;
                if (needsSelection && selected is null) return;
                try
                {
                    await act(selected);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    _notify(NotificationLevel.Error, e.Message);
                }

                await RefreshAsync();
            };
            return button;
        }

        var buttons = new OverflowBar { MaxRows = 1 };
        if (files.PackageFiles() is { } package) buttons.Add(Make("PackageFiles", "apk.files", _ => BrowsePackageAsync(package), false));
        buttons.Add(Make("IncludedAdd", "included.add", _ => AddAsync(), false));
        buttons.Add(Make("IncludedReplace", "included.replace", ReplaceAsync));
        buttons.Add(Make("IncludedExport", "included.export", ExportAsync));
        if (editImage is not null)
        {
            var paint = Make("IncludedEditImage", "textureItem.edit", file =>
            {
                if (file is not null && IncludedPictureCommand.IsPicture(file.Path)) editImage(file.Path);
                return Task.CompletedTask;
            });
            _gates[paint] = file => file is null ? "why.selectFile" : IncludedPictureCommand.IsPicture(file.Path) ? null : "why.selectPicture";
            buttons.Add(paint);
        }

        if (edit is not null)
        {
            buttons.Add(Make("IncludedEdit", "included.edit", file =>
            {
                if (file is not null) edit(file.Path);
                return Task.CompletedTask;
            }));
            _list.DoubleTapped += (_, _) =>
            {
                if (_list.SelectedItem is IncludedFile file) edit(file.Path);
            };
        }

        buttons.Add(Make("IncludedRename", "included.rename", RenameAsync));
        buttons.Add(Make("IncludedDelete", "included.delete", DeleteAsync));
        buttons.Add(Make("IncludedRefresh", "included.refresh", _ => Task.CompletedTask, false));
        _list.ItemTemplate = RowTemplate();
        _filter.TextChanged += (_, _) => Show();
        _list.SelectionChanged += (_, _) => RefreshGates();
        RefreshGates();
        var header = Columns();
        header.Margin = new Thickness(8, 0, 8, 2); // lines up with the list rows, which carry 8 px of padding
        foreach (var (column, key) in new[] { (0, "included.colName"), (1, "included.colType"), (2, "included.colSize"), (3, "included.colModified") }) Cell(header, column, Loc.Current[key], column == 2, true);
        var rows = new Control[] { _summary, buttons, _filter, header, _list };
        for (var i = 0; i < rows.Length; i++)
        {
            SetRow(rows[i], i);
            if (i < rows.Length - 1) rows[i].Margin = new Thickness(rows[i].Margin.Left, 0, rows[i].Margin.Right, 6);
            Children.Add(rows[i]);
        }

        RefreshAsync().Forget();
    }

    private async Task BrowsePackageAsync(IncludedFiles package)
    {
        if (this.FindAncestorOfType<Window>(true) is not { } owner) return;
        var window = new Window { Title = Loc.Current["apk.files"], Width = 860, Height = 560, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        DialogFrame.Show(window, new IncludedFilesView(_workspace, package, _askRisky, _notify), [DialogFrame.Action(window, Loc.Current["common.close"], "Close", window.Close, DialogRole.Cancel)]);
        await window.ShowDialog(owner);
    }

    internal static Avalonia.Controls.Templates.FuncDataTemplate<IncludedFile> RowTemplate() => new((f, _) =>
    {
        var row = Columns();
        if (f is null) return row; // a recycled container clears its content: the template is built for no file
        Cell(row, 0, f.Path);
        Cell(row, 1, Loc.Current[KindKeys[f.Kind]]);
        Cell(row, 2, Loc.Current.Format("included.sizeKb", ("size", $"{f.Size / 1024.0:0.#}")), true);
        Cell(row, 3, $"{f.Modified:yyyy-MM-dd HH:mm}");
        return row;
    });

    // Each button that needs a file: the language key of why it is disabled for the selected file, or null.
    private readonly Dictionary<Button, Func<IncludedFile?, string?>> _gates = [];

    private void RefreshGates()
    {
        foreach (var (button, why) in _gates) button.GateKey(why(_list.SelectedItem as IncludedFile));
    }

    private static readonly Dictionary<string, string> KindKeys = new() { ["audio"] = "included.kind.audio", ["images"] = "included.kind.images", ["text"] = "included.kind.text", ["libraries"] = "included.kind.libraries", ["other"] = "included.kind.other" };

    // Header and rows share these columns: name takes the rest, the others have a fixed width.
    private static Grid Columns()
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,110,90,150") };
        row.SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged) return;
            row.ColumnDefinitions[1].Width = new GridLength(e.NewSize.Width >= 400 ? 110 : 0);
            row.ColumnDefinitions[3].Width = new GridLength(e.NewSize.Width >= 560 ? 150 : 0);
        };
        return row;
    }

    private static void Cell(Grid row, int column, string text, bool right = false, bool muted = false)
    {
        var cell = new G3MStudio.Theme.MiddleEllipsisTextBlock { FullText = text, TextAlignment = right ? Avalonia.Media.TextAlignment.Right : Avalonia.Media.TextAlignment.Left, Margin = new Thickness(0, 0, 8, 0) };
        if (muted) cell.Classes.Add("muted");
        SetColumn(cell, column);
        row.Children.Add(cell);
    }

    private int _scanVersion;

    // The folder walk can be slow on a big game folder or a network share, so it runs off the UI thread; only the newest scan is shown.
    private async Task RefreshAsync()
    {
        var version = ++_scanVersion;
        var scan = await Task.Run(() => _files.Scan());
        if (version != _scanVersion) return;
        _scan = scan;
        Show();
    }

    private void Show()
    {
        var needle = _filter.Text?.Trim() ?? "";
        var shown = _scan.Files.Where(f => needle.Length == 0 || f.Path.Contains(needle, StringComparison.OrdinalIgnoreCase)).ToList();
        _list.ItemsSource = shown;
        _summary.Text = _scan.Files.Count == 0
            ? Loc.Current["included.empty"]
            : Loc.Current.Format(_scan.Truncated ? "included.summaryTruncated" : "included.summary", ("folder", _files.Root), ("count", _scan.Files.Count), ("size", $"{_scan.Files.Sum(f => f.Size) / 1048576.0:0.#}"));
    }

    private IStorageProvider? Storage => TopLevel.GetTopLevel(this)?.StorageProvider;

    private async Task AddAsync()
    {
        if (Storage is not { } storage) return;
        var picked = await Pick.FilesAsync(storage, new FilePickerOpenOptions { AllowMultiple = true });
        if (picked.Count == 0) return;
        var paths = picked.Select(p => p.TryGetLocalPath()).OfType<string>().ToArray();
        var (added, skipped, failed) = await Task.Run(() => _files.Add(paths));
        if (failed.Count > 0) _notify(NotificationLevel.Error, Loc.Current.Format("included.failed", ("files", string.Join(", ", failed))));
        _notify(skipped.Count > 0 ? NotificationLevel.Warning : NotificationLevel.Info, Loc.Current.Format("included.added", ("added", added.Count), ("skipped", skipped.Count)));
    }

    private async Task ReplaceAsync(IncludedFile? file)
    {
        if (file is null || Storage is not { } storage) return;
        var picked = await Pick.FilesAsync(storage, new FilePickerOpenOptions { AllowMultiple = false });
        if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } source) await Task.Run(() => _files.Replace(file.Path, source));
    }

    private async Task ExportAsync(IncludedFile? file)
    {
        if (file is null || Storage is not { } storage) return;
        var target = await Pick.SaveAsync(storage, new FilePickerSaveOptions { SuggestedFileName = file.Name });
        if (target?.TryGetLocalPath() is not { } path) return;
        await Task.Run(() => _files.Export(file.Path, path));
        await Pick.DeliverAsync(path);
    }

    private async Task RenameAsync(IncludedFile? file)
    {
        if (file is null || this.FindAncestorOfType<Window>(true) is not { } window) return;
        var name = await ProjectDialogs.AskTextAsync(window, Loc.Current["included.rename"], Loc.Current.Format("included.renamePrompt", ("name", file.Name)), file.Name, false);
        if (string.IsNullOrWhiteSpace(name) || name == file.Name) return;
        await ForceAsync((data, force) => _files.Rename(file.Path, name.Trim(), data, force), file.Name);
    }

    private Task DeleteAsync(IncludedFile? file) => file is null ? Task.CompletedTask : ForceAsync((data, force) => _files.Delete(file.Path, data, force), file.Name);

    // Same shape as the risky edits: try, warn on a refusal, then repeat with the force flag when the owner agrees.
    // The file IO runs off the UI thread; the lock is held only to read the model.
    private async Task ForceAsync(Action<GameMakerData?, bool> act, string name)
    {
        GameMakerData? data;
        using (_workspace.Lock.Read()) data = _workspace.Data;
        IncludedFileUseException refusal;
        try
        {
            await Task.Run(() => act(data, false));
            return;
        }
        catch (IncludedFileUseException e)
        {
            refusal = e;
        }

        if (await _askRisky(refusal, name)) await Task.Run(() => act(data, true));
    }
}
