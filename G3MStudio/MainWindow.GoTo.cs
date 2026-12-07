using G3MLib.DataFile;
using G3MStudio.Commands;
using G3MStudio.Core.Commands;
using G3MStudio.Core.Localization;
using G3MStudio.Core.Navigation;
using G3MStudio.Editor;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio;

/// <summary>Go To (Ctrl+T): the index over the open data file, the registry, the settings pages and the open tabs.</summary>
public sealed partial class MainWindow
{
    private const int PreviewLines = 40;

    public GoToWindow? GoToBox { get; private set; }

    public void GoTo() => ShowGoTo("", false);

    /// <summary>Ctrl+P: Go To limited to the resources and the code.</summary>
    public void QuickOpen() => ShowGoTo("", true);

    /// <summary>Ctrl+Shift+P: Go To with the command prefix typed; it also works with no data file open.</summary>
    public void ShowPalette() => ShowGoTo(">", false);

    private void ShowGoTo(string text, bool namesOnly)
    {
        var workspace = Workspaces.Current;
        if (workspace is null && text.Length == 0) return;
        // The 140,000 names of a big file are collected on the pool while the box opens; every key searches there too, so the UI thread never waits for either.
        var ui = GoToUiEntries(workspace);
        var data = GoToData(workspace);
        var all = Task.Run(async () => (IReadOnlyList<GoToEntry>)[.. await data, .. ui]);
        // Recent first: what was opened last, then the open tabs, latest first.
        var recent = Explorer.Model.Quick.Recent.Concat(Docking.Tabs.Tabs.Select(t => t.Key).Reverse()).ToList();
        GoToBox = new GoToWindow(_ => [], entry => GoToPreviewAsync(workspace, entry))
        {
            Picture = entry => LoadThumbnailAsync(entry.Key),
            SearchAsync = async (query, cancel) =>
            {
                var entries = await all;
                return await Task.Run(() => GoToSearch.RunCancellable(namesOnly ? [.. entries.Where(e => e.Kind is GoToKind.Resource or GoToKind.Code)] : entries, query, recent, cancel), cancel);
            },
        };
        GoToBox.Closed += (_, _) => GoToBox = null;
        GoToBox.Chosen += OpenGoTo;
        if (text.Length > 0) GoToBox.Text = text;
        if (text == ">") GoToBox.Title = Loc.Current["quick.goTo.paletteTitle"];
        _ = GoToBox.ShowDialog(this);
    }

    /// <summary>The enabled commands as Go To entries; the extra search text of a command that took over a removed duplicate's job is matched too.</summary>
    public static IEnumerable<GoToEntry> CommandEntries(CommandRegistry registry, Localizer loc) =>
        registry.All.Where(registry.IsEnabled).Select(c => new GoToEntry(GoToKind.Command, c.Title ?? PaletteTitle(c.Id, loc), c.Id, "", Shortcuts.Display(c.Shortcut),
            AppCommands.PaletteAlt.TryGetValue(c.Id, out var alt) ? loc[alt] : ""));

    /// <summary>The palette name of a command. The image editor's names repeat the main ones (Copy, Paste), so they carry their menu path: Image > Selection > Copy.</summary>
    public static string PaletteTitle(string id, Localizer loc)
    {
        var title = loc[AppCommands.TitleKey(id)];
        if (id.StartsWith("view.panel.", StringComparison.Ordinal)) return loc.Format("palette.showPanel", ("panel", title));
        if (!id.StartsWith("img.", StringComparison.Ordinal)) return title;
        var group = AppCommands.Submenu("menu.image", id);
        return group is null ? $"{loc["menu.image"]} > {title}" : $"{loc["menu.image"]} > {loc["menu.sub." + group]} > {title}";
    }

    /// <summary>The names of the data file and the built-in reference; reads only the data, so it can run on the pool while the box is open.</summary>
    private static List<GoToEntry> GoToDataEntries(Workspace? workspace)
    {
        var list = new List<GoToEntry>();
        using var held = workspace?.Lock.Read(); // an edit on the UI thread must not change the lists while they are read here
        foreach (var type in workspace is null ? [] : ResourceTypes.All)
        {
            GoToKind? kind = type.Key switch
            {
                "code" => GoToKind.Code,
                "strings" => GoToKind.Text,
                "functions" => GoToKind.Function,
                "variables" => GoToKind.Variable,
                _ => type.IsData ? null : GoToKind.Resource,
            };
            if (kind is not { } k || workspace is null || type.Items(workspace.Data) is not { } items) continue;
            list.AddRange(items.Select(ResourceTypes.NameOf).Select(name => k is GoToKind.Resource or GoToKind.Code ? Named(workspace.Nicknames, k, type.Key, name) : new GoToEntry(k, name, ResourceTypes.KeyOf(type.Key, name), type.Key)));
        }

        // Built-in names with a description; a constant group is a pattern and not a name to open.
        if (workspace is not null) list.AddRange(GmlNames.Reference.Entries.Where(e => e.Kind != G3MStudio.Core.GmlDocs.RefKind.Constant).Select(e => new GoToEntry(GoToKind.Reference, e.Name, "ref:" + e.Name, "", e.Summary)));
        return list;
    }

    private (Workspace? Workspace, int Version, int Nicknames, string Language, Task<List<GoToEntry>> Entries) _goToData;

    /// <summary>The data names, built once per state of the file (edit version, nicknames, language): opening Go To again costs nothing while nothing changed.</summary>
    private Task<List<GoToEntry>> GoToData(Workspace? workspace)
    {
        var key = (workspace, workspace?.History.Version ?? 0, workspace?.Nicknames.Version ?? 0, Loc.Current.Language);
        if (_goToData.Entries is { } cached && (_goToData.Workspace, _goToData.Version, _goToData.Nicknames, _goToData.Language) == key && !cached.IsFaulted) return cached;
        var entries = Task.Run(() => GoToDataEntries(workspace));
        _goToData = (key.workspace, key.Item2, key.Item3, key.Language, entries);
        return entries;
    }

    /// <summary>The commands, settings pages and open tabs; they live on the UI thread and are few.</summary>
    private List<GoToEntry> GoToUiEntries(Workspace? workspace)
    {
        var list = new List<GoToEntry>(CommandEntries(Registry, Loc.Current));
        list.AddRange(AppCommands.SettingsPages.Select(page => new GoToEntry(GoToKind.Setting, Loc.Current["settings." + page], page)));
        list.AddRange(Docking.Tabs.Tabs.Select(t => TabEntry(workspace?.Nicknames, t)));
        return list;
    }

    /// <summary>A resource or code entry shows its nickname; the real name is matched too, so both find it.</summary>
    private static GoToEntry Named(Nicknames nicknames, GoToKind kind, string type, string name)
    {
        var label = type == "code" ? nicknames.CodeLabel(name) : nicknames.Label(type, name);
        return new GoToEntry(kind, label, ResourceTypes.KeyOf(type, name), type, "", label == name ? "" : name);
    }

    private static GoToEntry TabEntry(Nicknames? nicknames, TabInfo tab)
    {
        var name = tab.Key[(tab.Key.IndexOf(':', StringComparison.Ordinal) + 1)..];
        var label = nicknames is null ? name : tab.Kind == "code" ? nicknames.CodeLabel(name) : nicknames.Label(tab.Key);
        return new GoToEntry(GoToKind.Tab, label, tab.Key, tab.Kind, "", label == name ? "" : name);
    }

    private void OpenGoTo(GoToEntry entry, GoToMode mode)
    {
        switch (entry.Kind)
        {
            case GoToKind.Command:
                Registry.Execute(entry.Key);
                return;
            case GoToKind.Setting:
                ShowSettings(Math.Max(0, Array.IndexOf(AppCommands.SettingsPages, entry.Key)));
                return;
            case GoToKind.Reference:
                Docking.ShowPanel("Reference");
                _reference.Show(entry.Name);
                return;
        }

        var kind = entry.Kind == GoToKind.Tab ? entry.Type : entry.Kind == GoToKind.Code ? "code" : "resource";
        if (Docking.OpenTab(kind, entry.Key, false) is not null && mode == GoToMode.Beside) SplitRight();
    }

    internal static async Task<string> GoToPreviewAsync(Workspace? workspace, GoToEntry entry)
    {
        switch (entry.Kind)
        {
            case GoToKind.Command:
                return $"{entry.Name}\n{entry.Detail}".Trim();
            case GoToKind.Setting:
                return entry.Name;
            case GoToKind.Reference:
                return entry.Name + "\n" + entry.Detail;
            case GoToKind.Text:
                return entry.Name.Length > 600 ? entry.Name[..600] + "..." : entry.Name;
        }

        var name = entry.Key[(entry.Key.IndexOf(':', StringComparison.Ordinal) + 1)..];
        if (workspace is null) return name;
        if (entry.Kind != GoToKind.Code && entry.Type != "code") return $"{entry.Name}{(entry.Alt.Length > 0 ? $" ({name})" : "")}\n{Loc.Current["explorer.type." + entry.Type]}";
        var text = await Task.Run(() =>
        {
            using (workspace.Lock.Read())
            {
                var data = workspace.Data;
                // Like its tab: a function inside another entry has no GML of its own, and an entry the decompiler gives up on shows its assembly.
                if (data.Code.ByName(name)?.ParentEntry is not null) return CodeText.Disassemble(data, name);
                return CodeLoader.Load(() => CodeText.Decompile(data, name, workspace.DecompileContext()), () => CodeText.Disassemble(data, name)).Text;
            }
        });
        return string.Join('\n', text.Split('\n', PreviewLines + 1).Take(PreviewLines));
    }
}
