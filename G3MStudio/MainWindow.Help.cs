using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using G3MLib.DataFile.Models;
using G3MStudio.Core.Navigation;
using G3MStudio.Core.Notifications;
using G3MStudio.Core.Workspace;
using G3MStudio.Editor;
using G3MStudio.Explorer;
using G3MStudio.Localization;

namespace G3MStudio;

/// <summary>Help menu and the Edit commands that go to the text editor having the focus.</summary>
public sealed partial class MainWindow
{
    public const string DocumentationUrl = "https://g3m.gitbook.io/g3mwiki/main/g3mstudio";
    public const string TelegramUrl = "https://t.me/y_hometg";
    public const string DiscordUrl = "https://discord.gg/2MFdvFfD9a";
    public const string BoostyUrl = "https://boosty.to/y114";

    public void ShowAbout() => _ = new AboutWindow(Workspaces.Settings.Current.InstallId, OpenWebUrl).ShowDialog(this);

    public void SendFeedback() => _ = new FeedbackWindow(CrashReporting.Active, (text, contact, diagnostics) =>
    {
        var sent = CrashReporting.SendFeedback(text, contact, diagnostics) == CaptureFeedbackResult.Success;
        Notify(sent ? NotificationLevel.Info : NotificationLevel.Warning, Loc.Current[sent ? "feedback.thanks" : "feedback.failed"]);
        return sent;
    }).ShowDialog(this);

    public void ReportProblem()
    {
        if (!UrlOpener(IssuesUrl)) Notify(NotificationLevel.Warning, Loc.Current.Format("help.noBrowser", ("url", IssuesUrl)));
    }

    public void OpenLogsFolder()
    {
        var folder = Directory.CreateDirectory(Workspaces.UserData.Combine("crashes")).FullName;
        if (!UrlOpener(folder)) Notify(NotificationLevel.Info, folder); // no file manager here: the path is the answer
    }

    public void CopyDiagnostics()
    {
        if (Clipboard is not { } clipboard) return;
        clipboard.SetTextAsync(CrashReporting.DiagnosticsText(Workspaces.Settings.Current.InstallId, Workspaces.UserData.Combine("crashes"))).Forget();
        Notify(NotificationLevel.Info, Loc.Current["diagnostics.copied"]);
    }

    /// <summary>Opens a web address or a folder with the system's default handler; tests replace it. False when it is neither, or the machine has no handler.</summary>
    public static Func<string, bool> UrlOpener { get; set; } = target =>
    {
        // The shell would run any file it is given, so only a web address or an existing folder goes to it.
        if (!(Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") && !Directory.Exists(target)) return false;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            return true;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or FileNotFoundException or PlatformNotSupportedException)
        {
            return false;
        }
    };

    /// <summary>Opens a page of the GML manual in the browser.</summary>
    public void OpenManual(string address)
    {
        if (!UrlOpener(address)) Notify(NotificationLevel.Warning, Loc.Current.Format("help.noBrowser", ("url", address)));
    }

    public void OpenDocumentation() => OpenWebUrl(DocumentationUrl);

    public void OpenTelegram() => OpenWebUrl(TelegramUrl);

    public void OpenDiscord() => OpenWebUrl(DiscordUrl);

    public void OpenBoosty() => OpenWebUrl(BoostyUrl);

    private void OpenWebUrl(string url)
    {
        if (!UrlOpener(url)) Notify(NotificationLevel.Warning, Loc.Current.Format("help.noBrowser", ("url", url)));
    }

    public void FindUsages() => FindUsages(true);

    /// <summary>The Inspector button: always the resource itself, never the word under the caret of an open code tab.</summary>
    public void FindUsagesOfResource() => FindUsages(false);

    private void FindUsages(bool wordUnderCaret)
    {
        // The same target as the Inspector: the tab in front, else the Explorer selection.
        // In a code editor the name under the caret is searched: a resource, or a variable or function used in code.
        if (wordUnderCaret && ActiveCodeTab is { } code && Workspaces.Current is { } open && GmlNames.WordAt(code.Text, code.Editor.CaretOffset) is { } word)
        {
            ShowNameUsagesAsync(open, word, code).Forget();
            return;
        }

        // Several selected entries: the places that use any of them, apart from the selection itself.
        if (Explorer.SelectedKeys.Count > 1 && Workspaces.Current is { } many && BulkResources.Split(Explorer.SelectedKeys) is { Count: > 1 } items)
        {
            ApplyCodeEditorsForSearch();
            Docking.ShowPanel("Usages");
            _usages.ShowAsync(Loc.Current.Format("organize.selectionName", ("count", items.Count)), FindAllAsync(many, items, [.. items])).Forget();
            return;
        }

        var key = (Docking.ActiveTabId is { } id ? Docking.Tabs.Get(id)?.Key : null) ?? Explorer.SelectedKey;
        if (Workspaces.Current is not { } workspace || key is null || ResourceTypes.SplitKey(key) is not var (type, name)) return;
        ApplyCodeEditorsForSearch();
        Docking.ShowPanel("Usages");
        _usages.ShowAsync(name, UsageSearch.FindAsync(workspace, type, name), workspace.Nicknames.Both(type, name)).Forget();
    }

    /// <summary>Lists the assets the resource in front uses; a double click on a row opens that asset.</summary>
    public void FindUses()
    {
        var key = (Docking.ActiveTabId is { } id ? Docking.Tabs.Get(id)?.Key : null) ?? Explorer.SelectedKey;
        if (Workspaces.Current is not { } workspace || key is null || ResourceTypes.SplitKey(key) is not var (type, name)) return;
        ApplyCodeEditorsForSearch();
        Docking.ShowPanel("Usages");
        _usages.ShowUsesAsync(name, UsesWithTypes(UsageSearch.FindUsesAsync(workspace, type, name)), workspace.Nicknames.Both(type, name)).Forget();
    }

    /// <summary>The picture of an entry (tooltips, hover cards, Go To), shared with the Explorer rows; null when it has none.</summary>
    private Task<Avalonia.Media.IImage?> LoadThumbnailAsync(string key) => _thumbs?.GetAsync(key) ?? Task.FromResult<Avalonia.Media.IImage?>(null);

    private static async Task<IReadOnlyList<UsageHit>> UsesWithTypes(Task<IReadOnlyList<UsageHit>> search) =>
        [.. (await search).Select(h => h with { Where = Loc.Current["explorer.type." + h.OwnerType] + "  " + h.Where })];

    private TilePickerView TilePicker(GameMakerBackground background, Workspace workspace)
    {
        var set = ResourceTypes.NameOf(background);
        var view = new TilePickerView(background, _textures, workspace, AutoTilesOf(workspace), () => ReplaceItemPictureAsync(workspace, "tileSets", set), () => EditImageOf("tileSets", set));
        if (view.AutoTiles is { } rules) rules.FilePicker = (title, save) => PickPatchFile(title, save, ".json");
        view.FindRequested += index => FindTileUses(workspace, background, index);
        return view;
    }

    /// <summary>Lists the rooms and layers that place a tile of a tile set, in the Usages panel.</summary>
    private void FindTileUses(Workspace workspace, GameMakerBackground background, int index)
    {
        var set = ResourceTypes.NameOf(background);
        Docking.ShowPanel("Usages");
        _usages.ShowAsync(set + " #" + index, UsageSearch.FindTileAsync(workspace, set, index), workspace.Nicknames.Both("tileSets", set) + " #" + index).Forget();
    }

    public void FindChildren()
    {
        var key = (Docking.ActiveTabId is { } id ? Docking.Tabs.Get(id)?.Key : null) ?? Explorer.SelectedKey;
        if (Workspaces.Current is not { } workspace || key is null || ResourceTypes.SplitKey(key) is not ("objects", var name)) return;
        Docking.ShowPanel("Usages");
        _usages.ShowAsync(name, UsageSearch.FindChildrenAsync(workspace, name), workspace.Nicknames.Both("objects", name)).Forget();
    }

    /// <summary>Deletes the selected unreferenced assets through the delete question as one undo step, then lists what is left.</summary>
    private async Task RemoveUnreferencedAsync(IReadOnlyList<UsageHit> hits)
    {
        if (Workspaces.Current is not { } workspace || !ApplyCodeEditors()) return;
        await DeleteManyAsync(workspace, [.. hits.SelectMany(h => h.OwnerType is { } type ? new[] { (type, h.OwnerName) } : [])]);
        FindUnreferenced();
    }

    /// <summary>Saves the rows of the Usages panel; a use in compiled code gets its line and text, as its row shows them.</summary>
    private async Task ExportUsagesAsync(IReadOnlyList<UsageHit> hits)
    {
        if (Workspaces.Current is not { } workspace) return;
        var (title, rows) = await UsageRowsAsync(workspace, hits);
        if (await ExportResultsAsync("usages", title, rows) is var (text, saved)) Notify(saved ? NotificationLevel.Info : NotificationLevel.Warning, text);
    }

    /// <summary>The title and rows of an export of the Usages panel. The panel can show another search while the code is read, so the export keeps the search it started from.</summary>
    internal async Task<(string Title, List<string[]> Rows)> UsageRowsAsync(Workspace workspace, IReadOnlyList<UsageHit> hits)
    {
        var (title, subject, shown) = (_usages.Status, _usages.Subject, hits.ToList());
        var rows = new List<string[]>(shown.Count);
        var uses = new Dictionary<string, int>(StringComparer.Ordinal); // the hits of each entry so far, as UseIndexOf counts them
        foreach (var hit in shown)
        {
            var skip = 0;
            if (hit.OwnerType == "code") uses[hit.OwnerName] = (skip = uses.GetValueOrDefault(hit.OwnerName)) + 1;
            var where = hit.OwnerType == "code" && hit.Where.Contains(" @", StringComparison.Ordinal) && await UsageDetailAsync(workspace, subject, hit, skip) is { Length: > 0 } line ? line : hit.Where;
            rows.Add(ExportRow(workspace, hit.OwnerType, hit.OwnerName, where));
        }

        return (title, rows);
    }

    /// <summary>One exported row: the kind of the entry, its name, its ID and where the use is.</summary>
    private static string[] ExportRow(Workspace workspace, string? type, string name, string where)
    {
        int? id = null;
        if (type is not null)
            using (workspace.Lock.Read()) id = ResourceTypes.IdOf(workspace.Data, ResourceTypes.KeyOf(type, name));
        return [type is null ? "" : Loc.Current["explorer.type." + type], name, id?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "", where];
    }

    /// <summary>Asks where to save a result list and writes it as CSV or Markdown, by the file type picked. Returns what to tell the user and whether the file was written, or null when nothing was picked.</summary>
    private async Task<(string Text, bool Saved)?> ExportResultsAsync(string fileName, string title, List<string[]> rows)
    {
        var file = await Pick.SaveAsync(StorageProvider, new FilePickerSaveOptions
        {
            Title = Loc.Current["usages.export"].TrimEnd('.'),
            DefaultExtension = "csv",
            SuggestedFileName = fileName + ".csv",
            FileTypeChoices = [new FilePickerFileType("CSV") { Patterns = ["*.csv"] }, new FilePickerFileType("Markdown") { Patterns = ["*.md"] }],
        });
        if (file?.TryGetLocalPath() is not { } path) return null;
        string[] header = [Loc.Current["usages.columnKind"], Loc.Current["usages.columnName"], Loc.Current["usages.columnId"], Loc.Current["usages.columnWhere"]];
        try
        {
            // The BOM lets spreadsheet programs read a CSV as UTF-8; Markdown goes without one.
            await File.WriteAllTextAsync(path, ResultExport.For(path, title, header, rows), new System.Text.UTF8Encoding(!ResultExport.IsMarkdown(path)));
            await Pick.DeliverAsync(path);
            var done = Loc.Current.Format("usages.exported", ("count", rows.Count), ("name", Path.GetFileName(path)));
            return (done, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            var failed = Loc.Current.Format("usages.exportFailed", ("reason", e.Message));
            return (failed, false);
        }
    }

    public void FindUnreferenced()
    {
        if (Workspaces.Current is not { } workspace) return;
        ApplyCodeEditorsForSearch();
        Docking.ShowPanel("Usages");
        _usages.ShowUnreferencedAsync(UsageSearch.FindUnreferencedAsync(workspace)).Forget();
    }

    /// <summary>Opens the entry an Explorer key names, in its code editor or its property editor.</summary>
    private void FindUsagesOfKey(string key)
    {
        if (Workspaces.Current is not { } workspace || ResourceTypes.SplitKey(key) is not var (type, name)) return;
        ApplyCodeEditorsForSearch();
        Docking.ShowPanel("Usages");
        _usages.ShowAsync(name, UsageSearch.FindAsync(workspace, type, name), workspace.Nicknames.Both(type, name)).Forget();
    }

    // A link of a grid nested in another editor (room layers, extensions) has no listener of its own.
    private void OnLinkRequested(object? sender, G3MStudio.Editor.LinkRequestedEventArgs e)
    {
        switch (e.Action)
        {
            case G3MStudio.Editor.LinkAction.Open: OpenEntry(e.Key); break;
            case G3MStudio.Editor.LinkAction.FindUsages: FindUsagesOfKey(e.Key); break;
            default: EditImageKey(e.Key); break;
        }

        e.Handled = true;
    }

    private void OpenEntry(string key)
    {
        if (ResourceTypes.SplitKey(key) is not var (type, name)) return;
        if (Workspaces.Current is { } workspace && !ResourceLinks.Exists(workspace, key))
        {
            Notify(NotificationLevel.Warning, Loc.Current.Format("link.missing", ("name", name)));
            return;
        }

        if (type == "code") OpenCodeAt(name, 1, 1);
        else Docking.OpenTab("resource", key, false);
    }

    internal void OpenUsage(UsageHit hit)
    {
        var subject = UsageSearch.CodeNameOf(_usages.Subject);
        if (hit.OwnerType == "code")
        {
            var skip = UseIndexOf(hit);
            OpenCodeAt(hit.OwnerName, LineOf(hit.Where), 1, subject, skip, int.TryParse(hit.Where.Split(':', 2)[0], out var line) ? line : 0);
        }
        else if (hit.OwnerType is { } type)
        {
            var key = ResourceTypes.KeyOf(type, hit.OwnerName);
            Docking.OpenTab("resource", key, false);
            if (hit.Where.Length > 0) Dispatcher.UIThread.Post(() => this.GetVisualDescendants().OfType<PropertyGridTab>().FirstOrDefault(p => p.Resource == key && p.IsVisible)?.Reveal(hit.Where), DispatcherPriority.Loaded);
        }
    }

    // A hit without a line is the n-th use of the name in this entry: the earlier hits of the same entry say which.
    private int UseIndexOf(UsageHit hit) => _usages.Hits.TakeWhile(h => h != hit).Count(h => h.OwnerType == "code" && h.OwnerName == hit.OwnerName);

    private readonly Dictionary<string, (int Version, Task<string> Text)> _usageTexts = [];

    /// <summary>The line and its text for a row that has only an instruction offset, read from the code tab of the entry when one is open, else from the decompiled entry (once per entry, only for rows that show).</summary>
    internal Task<string?> UsageDetailAsync(UsageHit hit) =>
        Workspaces.Current is { } workspace ? UsageDetailAsync(workspace, _usages.Subject, hit, UseIndexOf(hit)) : Task.FromResult<string?>(null);

    // The same for the skip-th use of the subject in the entry of the hit.
    private async Task<string?> UsageDetailAsync(Workspace workspace, string subject, UsageHit hit, int skip)
    {
        if (hit.OwnerType != "code" || subject.Length == 0) return null;
        var name = UsageSearch.CodeNameOf(subject);
        if (_codeTabs.Values.FirstOrDefault(t => t.Entry == hit.OwnerName) is { Text.Length: > 0 } tab) return UsageSearch.Describe(tab.Text, name, skip);
        var version = workspace.History.Version;
        if (_usageTexts.Count > 64) _usageTexts.Clear();
        if (!_usageTexts.TryGetValue(hit.OwnerName, out var cached) || cached.Version != version)
            _usageTexts[hit.OwnerName] = cached = (version, Task.Run(() =>
            {
                try
                {
                    using (workspace.Lock.Read()) return CodeText.Read(workspace, hit.OwnerName);
                }
                catch (Exception e) when (e is InvalidOperationException or NotSupportedException or ArgumentException) { return ""; }
            }));
        return UsageSearch.Describe(await cached.Text, name, skip);
    }

    public void ShowSearch()
    {
        // A word or phrase selected on one line of the front code tab becomes the query.
        var selected = ActiveCodeTab?.Editor.SelectedText;
        Docking.ShowPanel("Search");
        if (!string.IsNullOrEmpty(selected) && selected.AsSpan().IndexOfAny('\r', '\n') < 0) _search.SetQuery(selected);
        _search.FocusQuery();
    }

    public void ShowReplace()
    {
        ShowSearch();
        _search.FocusReplace();
    }

    public void SelectAll()
    {
        switch (KeyFocus?.GetFocusedElement())
        {
            case TextBox box: box.SelectAll(); break;
            case Control control when control.FindAncestorOfType<ImageEditorView>() is { } image: image.Run("img.selectAll"); break;
            case Control control when control.FindAncestorOfType<CodeEditorTab>() is { } tab: tab.Editor.SelectAll(); break;
            case Rooms.RoomView room: room.SelectAll(); break;
            case Control control when control.FindAncestorOfType<Editor.SpriteFramesView>(true) is { } frames: frames.SelectAll(); break;
        }
    }

    public void Find()
    {
        // The Explorer filter is the search box of the Explorer; a text file or shader box with the focus opens its own find panel; anything else goes to the code tab in front.
        var focused = KeyFocus?.GetFocusedElement() as Control;
        if (focused?.FindAncestorOfType<ExplorerView>() is not null) Explorer.FocusFilter();
        else if (focused?.FindAncestorOfType<TextFileView>() is { } textFile) textFile.ShowFind();
        else if (focused?.FindAncestorOfType<ShaderSourceView>() is { } shader && shader.ShowFind(focused)) { }
        else if (Docking.ActiveTabId is { } id && _codeTabs.TryGetValue(id, out var tab)) tab.ShowFind();
        else Explorer.FocusFilter();
    }
}
