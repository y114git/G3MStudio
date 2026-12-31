using Avalonia.VisualTree;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using G3MLib.DataFile;
using G3MStudio.Core.Commands;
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
    private readonly ListBox _list = new() { Name = "IncludedList", Classes = { "striped" }, SelectionMode = AppCommands.Mobile ? SelectionMode.Multiple | SelectionMode.Toggle : SelectionMode.Multiple };
    private IncludedScan _scan = new([], false);
    private bool _busy;
    private bool _changed;
    private bool? _writable;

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
        var buttons = new OverflowBar { MaxRows = 1 };
        Button Make(string name, string key, Func<IncludedFile[], Task> act, bool needsSelection = true, bool multiple = false, bool writes = false)
        {
            var button = new Button { Name = name, Content = Loc.Current[key], Margin = new Thickness(0, 0, 6, 0) };
            _gates[button] = count =>
                _busy ? "included.working" :
                writes && _writable == false ? "included.readOnly" :
                writes && _writable is null ? "included.working" :
                needsSelection && count == 0 ? "why.selectFile" :
                needsSelection && !multiple && count > 1 ? "included.selectOne" : null;
            button.Click += async (_, _) =>
            {
                var selected = Selected();
                if (_gates[button](selected.Length) is not null) return;
                buttons.More.Flyout?.Hide(); // or it takes the next tap in the list
                _busy = true;
                RefreshGates();
                try
                {
                    await act(selected);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
                {
                    _notify(NotificationLevel.Error, e.Message);
                }

                finally
                {
                    try
                    {
                        if (_changed) await UpdateUnsavedAsync();
                        await RefreshAsync();
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        _notify(NotificationLevel.Error, e.Message);
                    }

                    _busy = false;
                    RefreshGates();
                }
            };
            return button;
        }

        if (files.PackageFiles() is { } package) buttons.Add(Make("PackageFiles", "apk.files", _ => BrowsePackageAsync(package), false));
        buttons.Add(Make("IncludedAdd", "included.add", _ => AddAsync(), false));
        buttons.Add(Make("IncludedReplace", "included.replace", ReplaceAsync, multiple: true));
        buttons.Add(Make("IncludedExport", "included.export", ExportAsync, multiple: true));
        if (editImage is not null)
        {
            var paint = Make("IncludedEditImage", "textureItem.edit", selected =>
            {
                editImage(selected[0].Path);
                return Task.CompletedTask;
            });
            var gate = _gates[paint];
            _gates[paint] = count => gate(count) ?? (_list.SelectedItem is IncludedFile file && IncludedPictureCommand.IsPicture(file.Path) ? null : "why.selectPicture");
            buttons.Add(paint);
        }

        if (edit is not null)
        {
            buttons.Add(Make("IncludedEdit", "included.edit", selected =>
            {
                edit(selected[0].Path);
                return Task.CompletedTask;
            }));
            _list.DoubleTapped += (_, e) =>
            {
                if (!_busy && e.Source is StyledElement { DataContext: IncludedFile file }) edit(file.Path); // on phones the second tap clears the selection
            };
        }

        buttons.Add(Make("IncludedRename", "included.rename", selected => RenameAsync(selected[0]), writes: true));
        buttons.Add(Make("IncludedDelete", "included.delete", DeleteAsync, multiple: true, writes: true));
        buttons.Add(Make("IncludedRefresh", "included.refresh", _ =>
        {
            _writable = null;
            return Task.CompletedTask;
        }, false));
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

        _summary.Text = Loc.Current["included.working"];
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
        Cell(row, 2, Loc.Current.Format("included.sizeKb", ("size", $"{Math.Ceiling(f.Size / 102.4) / 10:0.#}")), true);
        Cell(row, 3, $"{f.Modified:yyyy-MM-dd HH:mm}");
        return row;
    });

    // Each button that needs a file: the language key of why it is disabled for the selected file, or null.
    private readonly Dictionary<Button, Func<int, string?>> _gates = [];

    private IncludedFile[] Selected() => _list.SelectedItems?.OfType<IncludedFile>().ToArray() ?? [];

    private void RefreshGates()
    {
        var count = _list.SelectedItems?.Count ?? 0;
        foreach (var (button, why) in _gates) button.GateKey(why(count));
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
        var cell = new MiddleEllipsisTextBlock { FullText = text, TextAlignment = right ? Avalonia.Media.TextAlignment.Right : Avalonia.Media.TextAlignment.Left, Margin = new Thickness(0, 0, 8, 0) };
        if (muted) cell.Classes.Add("muted");
        SetColumn(cell, column);
        row.Children.Add(cell);
    }

    private int _scanVersion;

    // The folder walk can be slow on a big game folder or a network share, so it runs off the UI thread; only the newest scan is shown.
    private async Task RefreshAsync()
    {
        var version = ++_scanVersion;
        var writable = _writable;
        var (scan, canWrite) = await Task.Run(() => (_files.Scan(int.MaxValue), writable ?? _files.Archive?.CanWrite() ?? true));
        if (version != _scanVersion) return;
        _scan = scan;
        _writable = canWrite;
        Show();
        RefreshGates();
    }

    private void Show()
    {
        var needle = _filter.Text?.Trim() ?? "";
        var shown = _scan.Files.Where(f => needle.Length == 0 || f.Path.Contains(needle, StringComparison.OrdinalIgnoreCase)).ToList();
        _list.ItemsSource = shown;
        _summary.Text = _scan.Files.Count == 0
            ? Loc.Current["included.empty"]
            : Loc.Current.Format(_scan.Truncated ? "included.summaryTruncated" : "included.summary", ("folder", _files.Shown), ("count", _scan.Files.Count), ("size", $"{Math.Ceiling(_scan.Files.Sum(f => f.Size) / 104857.6) / 10:0.#}"));
    }

    private IStorageProvider? Storage => TopLevel.GetTopLevel(this)?.StorageProvider;

    private async Task AddAsync()
    {
        if (Storage is not { } storage) return;
        var picked = await Pick.FilesAsync(storage, new FilePickerOpenOptions { AllowMultiple = true });
        if (picked.Count == 0) return;
        var paths = picked.Select(p => p.TryGetLocalPath()).OfType<string>().ToArray();
        if (!await ConfirmApkAsync(paths.Select(Path.GetFileName).OfType<string>())) return;
        var (added, skipped, failed) = await Task.Run(() => _files.Add(paths));
        _changed |= added.Count > 0;
        if (failed.Count > 0) _notify(NotificationLevel.Error, Loc.Current.Format("included.failed", ("files", string.Join(", ", failed))));
        _notify(skipped.Count > 0 ? NotificationLevel.Warning : NotificationLevel.Info, Loc.Current.Format("included.added", ("added", added.Count), ("skipped", skipped.Count)));
    }

    private async Task ReplaceAsync(IncludedFile[] files)
    {
        if (Storage is not { } storage || !await ConfirmApkAsync(files.Select(file => file.Path))) return;
        var picked = await Pick.FilesAsync(storage, new FilePickerOpenOptions { AllowMultiple = files.Length > 1, Title = Loc.Current[files.Length > 1 ? "included.replaceMany" : "included.replace"] });
        var sources = picked.Select(file => file.TryGetLocalPath()).OfType<string>().ToArray();
        if (sources.Length == 0) return;
        var byName = sources.ToLookup(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase);
        List<string> skipped = [];
        await EachAsync(files, async file =>
        {
            var source = files.Length == 1 ? sources[0] : byName[file.Name].Take(2).ToArray() is [var match] ? match : null;
            if (source is null) { skipped.Add(file.Path); return; }
            await Task.Run(() => _files.Replace(file.Path, source));
            _changed = true;
        });
        if (skipped.Count > 0)
            _notify(NotificationLevel.Warning, Loc.Current.Format("included.replaceSkipped", ("files", string.Join(", ", skipped))));
    }

    private async Task ExportAsync(IncludedFile[] files)
    {
        if (Storage is not { } storage) return;
        if (files is [var single])
        {
            var target = await Pick.SaveAsync(storage, new FilePickerSaveOptions { SuggestedFileName = single.Name });
            if (target?.TryGetLocalPath() is not { } path) return;
            await Task.Run(() => _files.Export(single.Path, path));
            await Pick.DeliverAsync(path);
            return;
        }

        var picked = await Pick.FoldersAsync(storage, new FolderPickerOpenOptions { Title = Loc.Current["included.export"] });
        if (picked.Count == 0 || Pick.FolderPath(picked[0]) is not { } root) return;
        await EachAsync(files, file => Task.Run(() => _files.ExportToFolder(file.Path, root)));
    }

    private async Task RenameAsync(IncludedFile file)
    {
        if (this.FindAncestorOfType<Window>(true) is not { } window) return;
        var name = await ProjectDialogs.AskTextAsync(window, Loc.Current["included.rename"], Loc.Current.Format("included.renamePrompt", ("name", file.Name)), file.Name, false);
        if (string.IsNullOrWhiteSpace(name) || name == file.Name) return;
        if (!await ConfirmApkAsync([file.Path, IncludedFiles.RenamePath(file.Path, name.Trim())])) return;
        await ForceAsync((data, force) => _files.RenameAsync(file.Path, name.Trim(), data, force), file.Name);
    }

    private async Task DeleteAsync(IncludedFile[] files)
    {
        if (await ConfirmApkAsync(files.Select(file => file.Path)))
            await EachAsync(files, file => ForceAsync((data, force) => _files.DeleteAsync(file.Path, data, force), file.Name));
    }

    private Task<bool> ConfirmApkAsync(IEnumerable<string> names) => names.FirstOrDefault(_files.IsApkRuntimeFile) is { } name
        ? _askRisky(new RiskyRefusalException("risky.includedApkTitle", "included.apkRuntime", Loc.Current["included.apkRuntime"]), name)
        : Task.FromResult(true);

    private async Task EachAsync(IncludedFile[] files, Func<IncludedFile, Task> action)
    {
        foreach (var file in files)
        {
            try { await action(file); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
            {
                _notify(NotificationLevel.Error, e.Message);
            }
        }
    }

    private async Task UpdateUnsavedAsync()
    {
        _changed = false;
        var window = this.FindAncestorOfType<Window>(true);
        if ((window as MainWindow ?? window?.Owner as MainWindow) is { } main)
        {
            var pending = _workspace.Archive is { } archive
                ? await Task.Run(() => archive.Pending() || archive.Unsent)
                : _files.IsUnpackedApk;
            main.IncludedFilesChanged(_workspace, pending, _files.IsUnpackedApk);
        }
    }

    // Same shape as the risky edits: try, warn on a refusal, then repeat with the force flag when the owner agrees.
    // The file IO runs off the UI thread; the lock is held only to read the model.
    private async Task ForceAsync(Func<GameMakerData?, bool, Task> act, string name)
    {
        GameMakerData? data;
        using (_workspace.Lock.Read()) data = _workspace.Data;
        IncludedFileUseException refusal;
        try
        {
            await Task.Run(() => act(data, false));
            _changed = true;
            return;
        }
        catch (IncludedFileUseException e)
        {
            refusal = e;
        }

        if (await _askRisky(refusal, name))
        {
            await Task.Run(() => act(data, true));
            _changed = true;
        }
    }
}
