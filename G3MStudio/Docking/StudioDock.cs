using G3MStudio.Core.Commands;
using G3MStudio.Localization;
using Avalonia;
using Avalonia.Threading;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Dock.Avalonia.Controls;
using Dock.Model.Avalonia;
using Dock.Model.Avalonia.Controls;
using Dock.Model.Avalonia.Json;
using Dock.Model.Controls;
using Dock.Model.Core;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Docking;

/// <summary>
/// The panel layout (design/shell.md sections 9 and 10): a left, right and bottom tool dock around the editor area, whose groups
/// hold the editor tabs. The layout is JSON text; panel and editor content is not part of it and is attached again by id after
/// every load. Tab state (preview, pinned) lives in <see cref="Tabs"/>.
/// </summary>
public sealed partial class StudioDock
{
    /// <summary>Editor groups at most (design/shell.md 9.3).</summary>
    public const int MaxGroups = 4;

    /// <summary>Class on the dock control while a moved tab gets its new tab control (see <c>Moved</c>); the tab fills of Motion do not fade under it.</summary>
    public const string MovingClass = "tabsMoving";

    private readonly AvaloniaDockSerializer _serializer = new();
    private readonly Func<string, Control?> _panel;
    private readonly Func<TabInfo, Control?> _editor;
    private DockControl? _control;
    private Point _pointer; // the last pointer position over the dock, to tell where a dragged tab was let go
    private IDocumentDock? _group;

    // The dock a tab strip item belongs to, so the one class handler below reaches the right tab list.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DockControl, StudioDock> Docks = [];

    static StudioDock()
    {
        Control.LoadedEvent.AddClassHandler<DocumentTabStripItem>((item, _) =>
        {
            if (Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<DockControl>(item) is { } control && Docks.TryGetValue(control, out var dock) && item.DataContext is IDockable { Id: { } id } && dock.Tabs.Get(id) is { } tab)
                dock.Hover(item, tab);
        });

        Control.LoadedEvent.AddClassHandler<ToolChromeControl>((chrome, _) => ToolHeaderFit.Watch(chrome));
        Control.LoadedEvent.AddClassHandler<DocumentTabStrip>((strip, _) =>
        {
            TabStripFit.Watch(strip);
            if (Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<DockControl>(strip) is { } control && Docks.TryGetValue(control, out var dock)) dock.FitTabList(strip);
        });
        Control.LoadedEvent.AddClassHandler<ToolTabStrip>((strip, _) => TabStripFit.Watch(strip));

        // The arrows that scroll an overflowing tab strip are RepeatButtons in the outer columns of a three column grid inside a strip.
        Control.LoadedEvent.AddClassHandler<RepeatButton>((button, _) =>
        {
            if (button.Parent is not Grid { ColumnDefinitions.Count: 3 }) return;
            var column = Grid.GetColumn(button);
            if (column == 0) button.Classes.Add("tabScrollLeft");
            else if (column == 2) button.Classes.Add("tabScrollRight");
        });
    }

    /// <summary>Called with each new floating window, so it gets what the main window gives its own content (the link pictures and the link handler).</summary>
    public Action<Window>? FloatCreated { get; set; }

    /// <param name="panel">Content of a tool panel by id ("Explorer", ...); "EmptyEditors" is shown in an editor group without tabs.</param>
    /// <param name="editor">Content of an editor tab, or null when it has none.</param>
    public StudioDock(Func<string, Control?>? panel = null, Func<TabInfo, Control?>? editor = null)
    {
        _panel = panel ?? (_ => null);
        _editor = editor ?? (_ => null);
        Factory = _factory = new StudioFactory { Home = this, Leave = Leave, Abort = d => { if (TabItemOf(d) is { } item) G3MStudio.Theme.Motion.Cancel(item); } };
        Layout = Create();
        Changed += RefreshHiddenStrips;
        Changed += HideFoldedSplitters;
        Factory.DockableClosed += (_, e) =>
        {
            // The last tab of a group leaves its host in the dock's tree until another tab replaces it; without this the editor and what it holds (the open file) stay reachable.
            if (e.Dockable is Document closed) Release(closed);
            if (e.Dockable?.Id is { } id)
            {
                Tabs.Remove(id);
                _history.Forget(id);
            }

            Changed?.Invoke();
        };
        Factory.ActiveDockableChanged += (_, e) =>
        {
            if (e.Dockable?.Owner is IDocumentDock group) _group = group;
            if (e.Dockable is Document doc && !_stepping) _history.Record(doc.Id);
            if (e.Dockable is Document) CloseDrawers();
            SwitchFade(e.Dockable);
            Changed?.Invoke();
        };
        Factory.DockableAdded += (_, e) =>
        {
            AnimateTabs();
            OpenMotion(e.Dockable);
            Changed?.Invoke();
        };
        Factory.DockableRestored += (_, e) => ReapplyShare(e.Dockable?.Owner as IToolDock);
        Factory.DockableUnpinned += (_, e) => ReapplyShare(e.Dockable?.Owner as IToolDock);
        Factory.DockableRemoved += (_, _) => { CloseEmptyFloats(); Changed?.Invoke(); };
        Factory.DockableMoved += (_, _) => { CloseEmptyFloats(); Changed?.Invoke(); };
        Factory.WindowRemoved += (_, e) => RememberFloat(e.Window);
        Factory.WindowAdded += (_, e) => RecallFloat(e.Window);
    }

    // The library opens a floated panel at the bounds of the dock it left; the size the user gave the window is kept per panel for the next float.
    // A window's layout is already empty when it is removed, so its panel id is noted when it opens.
    private readonly Dictionary<string, (double X, double Y, double Width, double Height)> _floatBounds = [];
    private readonly Dictionary<IDockWindow, string> _floatKeys = [];

    private void RememberFloat(IDockWindow? window)
    {
        if (window is not null && _floatKeys.Remove(window, out var key) && window.Width > 0 && window.Height > 0) _floatBounds[key] = (window.X, window.Y, window.Width, window.Height);
    }

    private void RecallFloat(IDockWindow? window)
    {
        if (window?.Layout?.VisibleDockables?.FirstOrDefault()?.Id is not { } key) return;
        _floatKeys[window] = key;
        // The library sets the window bounds from the old dock after this event, so the kept ones go on top a moment later.
        if (_floatBounds.TryGetValue(key, out var b)) Dispatcher.UIThread.Post(() =>
        {
            (window.X, window.Y, window.Width, window.Height) = b;
            window.Host?.SetSize(b.Width, b.Height);
            window.Host?.SetPosition(b.X, b.Y);
        });
    }

    /// <summary>Set on a tab's document while it is a preview tab; the tab header style reads it.</summary>
    public static readonly AttachedProperty<bool> IsPreviewProperty = AvaloniaProperty.RegisterAttached<StudioDock, AvaloniaObject, bool>("IsPreview");

    public static readonly IValueConverter ItalicWhenTrue = new FuncValueConverter<bool, FontStyle>(preview => preview ? FontStyle.Italic : FontStyle.Normal);

    public Factory Factory { get; }
    private readonly StudioFactory _factory;

    public IRootDock Layout { get; private set; }

    public EditorTabs Tabs { get; } = new();

    /// <summary>Layout or tabs changed: the owner saves the view state.</summary>
    public event Action? Changed;

    /// <summary>A tab was opened or brought to the front by <see cref="OpenTab"/>.</summary>
    public event Action<TabInfo>? Opened;

    public static IReadOnlyList<string> Panels => AppCommands.Panels;

    // The tab of the long "Function Reference" title shows a short one; menus and the palette keep the full title.
    private static string PanelTitle(string id) => Loc.Current[id == "Reference" ? "panel.referenceTab" : "panel." + id.ToLowerInvariant()];

    /// <summary>Shows the layout in the control; later Restore and Reset swap the layout of the same control.</summary>
    public void Attach(DockControl control)
    {
#if MOBILE
        control.EnableManagedWindowLayer = true;
#endif
        _control = control;
        Docks.AddOrUpdate(control, this);
        control.Factory = Factory;
        control.Layout = Layout;
        control.AddHandler(InputElement.PointerMovedEvent, (_, e) => _pointer = e.GetPosition(control), RoutingStrategies.Tunnel, handledEventsToo: true);
        ToolMenu.Hook(control, this);
        AnimateTabs();
        HideFoldedSplitters();
    }

    public string Save()
    {
        RememberShares();
        var layout = System.Text.Json.Nodes.JsonNode.Parse(_serializer.Serialize(Layout));
        if (_portrait) SaveAsLandscape(layout, DockIds.Where(id => id != "BottomDock" && _landscapeOpen.Contains(Side(id))).Sum(id => _openShare.GetValueOrDefault(id, DefaultShare(id))));
        CarryShares(layout);
        return layout?.ToJsonString() ?? "";
    }

    // A layout saved in portrait is saved as the landscape one it came from, so the next start does not open with a drawer over the editor.
    private void SaveAsLandscape(System.Text.Json.Nodes.JsonNode? node, double sides)
    {
        if (node is System.Text.Json.Nodes.JsonObject item && item["Id"] is System.Text.Json.Nodes.JsonValue { } name && name.TryGetValue<string>(out var id) && item["Proportion"] is not null)
        {
            if (id is "LeftDock" or "RightDock")
            {
                var share = _landscapeOpen.Contains(Side(id)) ? _openShare.GetValueOrDefault(id, DefaultShare(id)) : FoldedShare;
                (item["Proportion"], item["CollapsedProportion"]) = (share, share); // two nodes: a JSON node has one parent
            }
            else if (id == "Centre") item["Proportion"] = Math.Max(0.1, 1 - sides);
        }

        foreach (var child in node switch { System.Text.Json.Nodes.JsonObject o => o.Select(p => p.Value), System.Text.Json.Nodes.JsonArray a => a.AsEnumerable(), _ => [] }) SaveAsLandscape(child, sides);
    }

    // The saved layout carries the share a folded dock opens with (see _openShare). It is written into the saved text only: a share set on the live dock is
    // taken by the layout control as the size of the dock, which opened a folded dock a little smaller each time the view was saved.
    private void CarryShares(System.Text.Json.Nodes.JsonNode? node)
    {
        switch (node)
        {
            case System.Text.Json.Nodes.JsonObject item:
                if (item["Id"] is System.Text.Json.Nodes.JsonValue { } name && name.TryGetValue<string>(out var id) && item["Proportion"] is System.Text.Json.Nodes.JsonValue { } size && size.TryGetValue<double>(out var folded) && folded <= FoldedShare && _openShare.TryGetValue(id, out var share)) item["CollapsedProportion"] = share;
                foreach (var (_, child) in item) CarryShares(child);
                break;
            case System.Text.Json.Nodes.JsonArray list:
                foreach (var child in list) CarryShares(child);
                break;
        }
    }

    public ViewState Capture(string? selected) => new(Save(), [.. Tabs.Tabs], selected);

    /// <summary>Puts a saved layout and its tabs back. Tabs whose resource <paramref name="exists"/> no longer is are dropped silently.</summary>
    public void Restore(ViewState state, Func<TabInfo, bool> exists)
    {
        Tabs.Load(state.Tabs);
        try
        {
            Restore(state.Dock);
        }
        catch (FormatException)
        {
            // A damaged saved layout must not keep the file from opening: the default layout stays and the saved tabs are dropped with it.
            Tabs.Load([]);
            return;
        }

        Tabs.Prune(exists);
        foreach (var doc in Documents().Where(d => Tabs.Get(d.Id) is null).ToList()) CloseNow(doc);
        Fill(Layout);
        RetitleTabs(); // the layout holds the titles of the last save, and a nickname may have changed since
    }

    public void Restore(string json)
    {
        IRootDock? layout;
        try
        {
            layout = _serializer.Deserialize<IRootDock>(json);
        }
        catch (System.Text.Json.JsonException e)
        {
            throw new FormatException("The saved layout could not be read.", e);
        }

        Use(layout ?? throw new FormatException("The saved layout could not be read."));
    }

    /// <summary>Places the panels as a saved layout does and keeps the editors that are open (the documents inside the saved layout are dropped).</summary>
    public void ApplyLayout(string json)
    {
        var tabs = Tabs.Tabs.ToList();
        Restore(json);
        foreach (var document in Documents().ToList()) CloseNow(document);
        foreach (var tab in tabs) AddDocument(tab, Group());
        Fill(Layout);
        Changed?.Invoke();
    }

    /// <summary>The Code preset: a narrow Inspector and a tall bottom dock that starts on Problems, for working in code. Every panel is still there and open editors stay.</summary>
    public void ApplyCodePreset() => ApplyPreset("code");

    /// <summary>The Canvas preset (Rooms focus): slim side docks and a short bottom dock, so a room or a sprite gets most of the window. Every panel is still there and open editors stay.</summary>
    public void ApplyCanvasPreset() => ApplyPreset("canvas");

    /// <summary>One of <see cref="LayoutBook.BuiltIn"/>: studio (19, 59, 19 with the bottom dock under the centre), wide, code, canvas or minimal. Open editors stay.</summary>
    public void ApplyPreset(string preset)
    {
        var tabs = Tabs.Tabs.ToList();
        var openEditors = Find<IDockable>(OpenEditorsId) is not null; // optional, so a preset does not bring it, but it keeps one that is open
        Use(Create(preset));
        foreach (var tab in tabs) AddDocument(tab, Group());
        if (openEditors) ShowPanel(OpenEditorsId);
        Changed?.Invoke();
    }

    public T? Find<T>(string id) where T : class, IDockable => All(Layout).OfType<T>().FirstOrDefault(d => d.Id == id);

    public IEnumerable<Document> Documents() => All(Layout).OfType<Document>();

    public Document? DocumentOf(string id) => Documents().FirstOrDefault(d => d.Id == id);

    public IEnumerable<IDocumentDock> Groups() => All(Layout).OfType<IDocumentDock>();

    /// <summary>Opens or focuses the editor tab of a resource. A preview tab replaces the preview tab of the same group.</summary>
    public TabInfo? OpenTab(string kind, string key, bool preview)
    {
        if (Group() is not { } group) return null;
        HangMonitor.Note("open tab " + kind);
        var (tab, replaced, created) = Tabs.Open(kind, key, preview, t => DocumentOf(t.Id)?.Owner == group);
        if (created) AddDocument(tab, group);
        else if (DocumentOf(tab.Id) is { } doc)
        {
            Mark(doc, tab);
            Activate(doc);
            Raise(doc);
        }
        else AddDocument(tab, group); // the tab is known but its document is gone: show it again instead of leaving the click without effect

        // After the add, so a group that holds only the old preview tab is not removed first.
        if (replaced is not null && DocumentOf(replaced.Id) is { } old) CloseNow(old);
        Tabs.Visit(tab.Id, kind, key);
        Changed?.Invoke();
        Opened?.Invoke(tab);
        return tab;
    }

    /// <summary>Reopens the tab closed last (Ctrl+Shift+T) whose resource still exists; false when none is left.</summary>
    public bool ReopenClosed(Func<string, string, bool> exists)
    {
        if (Tabs.PopClosed(exists) is not { } closed) return false;
        OpenTab(closed.Kind, closed.Key, false);
        return true;
    }

    /// <summary>Brings the next (1) or previous (-1) tab of the group in front, wrapping around.</summary>
    public void CycleTab(int direction)
    {
        if (Group() is not { VisibleDockables: { Count: > 1 } items } group) return;
        var at = items.ToList().FindIndex(d => d == group.ActiveDockable);
        if (items[(Math.Max(at, 0) + direction + items.Count) % items.Count] is Document next) Activate(next);
    }

    /// <summary>Back (-1) or forward (1) through the resources the tab in front showed, skipping the ones that are gone; the tab then shows that resource.</summary>
    public bool Navigate(int direction, Func<string, string, bool> exists, Action<string>? retargeting = null)
    {
        if (ActiveTabId is not { } id || Tabs.Step(id, direction, exists) is not { } tab || DocumentOf(id) is not { } doc) return false;
        retargeting?.Invoke(id);
        doc.Title = Title(tab);
        Show(doc, tab);
        Changed?.Invoke();
        return true;
    }

    /// <summary>The tab shown in the group last used, or null.</summary>
    /// <summary>True when the tab is the front tab of its group, so its editor is on screen.</summary>
    public bool IsInFront(string id) => DocumentOf(id) is { Owner: IDock { ActiveDockable: { } front } } doc && front == doc;

    public string? ActiveTabId => (Group()?.ActiveDockable as Document)?.Id;

    /// <summary>
    /// Brings a panel into view wherever it is: its tab is selected, a folded dock opens, a floating window comes to the front, a panel parked
    /// as auto-hide or hidden returns to its dock. A panel missing from the layout (a layout saved before the panel existed) is added to the bottom dock.
    /// </summary>
    public void ShowPanel(string id)
    {
        var panel = Find<IDockable>(id) ?? Parked(id);
        if (panel is null)
        {
            if (!Panels.Contains(id) || (id == OpenEditorsId ? SideDock("LeftDock") : Find<IDock>("BottomDock")) is not { } home) return;
            var tool = new Tool { Id = id, Title = PanelTitle(id), Content = PanelHost(id, _panel(id) ?? new TextBlock { Text = id }) };
            Factory.AddDockable(home, tool);
            panel = tool;
        }
        else if (!All(Layout).Contains(panel))
        {
            if (Roots().Any(r => r.HiddenDockables?.Contains(panel) == true)) Factory.RestoreDockable(panel);
            else Factory.UnpinDockable(panel);
            ReapplyShare(panel.Owner as IToolDock); // only after a restore: a visible panel keeps the share the user just dragged
        }

        if (panel.Owner is IToolDock { Id: { } dockId } owner && DockIds.Contains(dockId) && owner.Proportion <= FoldedShare) ToggleDock(Side(dockId));
        Factory.SetActiveDockable(panel);
        Raise(panel);
    }

    private IEnumerable<IRootDock> Roots() => All(Layout).OfType<IRootDock>();

    // A panel that is hidden or pinned (auto-hide) sits in a root's side lists, outside the visible tree.
    private Tool? Parked(string id) => Roots().SelectMany(r => (r.HiddenDockables ?? []).Concat(r.LeftPinnedDockables ?? []).Concat(r.RightPinnedDockables ?? []).Concat(r.TopPinnedDockables ?? []).Concat(r.BottomPinnedDockables ?? [])).OfType<Tool>().FirstOrDefault(t => t.Id == id);

    // A panel in a floating window: restore the window when minimized and put it in front.
    private void Raise(IDockable panel)
    {
        var window = (Layout.Windows ?? []).FirstOrDefault(w => w.Layout is IDockable root && Docked(root).Contains(panel));
        if (window?.Host is not { } host) return;
        if (host.GetWindowState() == DockWindowState.Minimized) host.SetWindowState(DockWindowState.Normal);
        window.Present(false);
        Factory.ActivateWindow(panel);
    }

    // Two panels or tabs with one id (a damaged saved layout) would make each lookup find another one: the first stays.
    private void DropDuplicates()
    {
        var seen = new HashSet<string>();
        foreach (var tool in All(Layout).Where(d => d is Tool or Document).ToList())
            // A panel this system leaves out (not in AppCommands.Panels) goes too, when a saved layout still has it.
            if (tool.Id is { } id && (!seen.Add(id) || (tool is Tool && !Panels.Contains(id)))) Factory.RemoveDockable(tool, false);
    }

    /// <summary>A resource was renamed: its tabs follow it and show the editor again, because the old one is bound to the old name.</summary>
    public void Rekey(string oldKey, string newKey, Action<string>? retargeting = null)
    {
        Tabs.Rekey(oldKey, newKey);
        foreach (var tab in Tabs.Tabs.Where(t => t.Key == newKey).ToList())
        {
            if (DocumentOf(tab.Id) is not { } doc) continue;
            retargeting?.Invoke(tab.Id);
            Retitle(doc, tab);
            Show(doc, tab);
        }

        Changed?.Invoke();
    }

    // The group last used for a tab, else the first.
    private IDocumentDock? Group() => _group is not null && All(Layout).Contains(_group) ? _group : Groups().FirstOrDefault();

    private void AddDocument(TabInfo tab, IDocumentDock? group)
    {
        if (group is null) return;
        var doc = new Document { Id = tab.Id, Title = Title(tab) };
        Show(doc, tab);
        Mark(doc, tab);
        Factory.AddDockable(group, doc);
        Activate(doc);
    }

    /// <summary>The tab keeps one host control for its whole life and the editor is swapped inside it: the dock does not show a new Content once it has shown one.</summary>
    private void Show(Document doc, TabInfo tab)
    {
        var editor = _editor(tab) ?? new TextBlock { Text = Title(tab) };
        if (doc.Content is ContentControl host) host.Content = editor;
        else doc.Content = new ContentControl { Content = editor, HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch };
    }

    // Pinned tabs have no close button; preview tabs are italic.
    private static void Mark(Document doc, TabInfo tab)
    {
        doc.CanClose = !tab.Pinned;
        doc.SetValue(IsPreviewProperty, tab.Preview);
    }

    /// <summary>The text of a tab title for its tab, when it is not the plain name of its key (a nickname); null shows the name.</summary>
    public Func<TabInfo, string?>? TitleOf { get; set; }

    private string Title(TabInfo tab) => TitleOf?.Invoke(tab) ?? (tab.Key.IndexOf(':', StringComparison.Ordinal) is var colon and >= 0 ? tab.Key[(colon + 1)..] : tab.Key);

    /// <summary>The titles changed without the tabs changing (a nickname was set).</summary>
    public void RetitleTabs()
    {
        foreach (var doc in Documents().ToList())
            if (Tabs.Get(doc.Id) is { } tab) Retitle(doc, tab);
    }

    private void Retitle(Document doc, TabInfo tab)
    {
        doc.Title = Title(tab);
        if (TabItemOf(doc) is { } item) Hover(item, tab); // the card of the tab holds its key and its plain text, so a rename or a new title needs a new one
    }

    // Hovering the tab of a resource shows its card (picture, ID), like the Explorer row of it.
    private void Hover(Control item, TabInfo tab)
    {
        if (ResourceTypes.SplitKey(tab.Key) is not null) G3MStudio.Explorer.HoverCards.Attach(item, tab.Key, Title(tab));
    }

    private void Activate(Document doc)
    {
        Factory.SetActiveDockable(doc);
        if (doc.Owner is IDock owner) Factory.SetFocusedDockable(owner, doc);
    }

    // Walks the docked tree and the floating windows; Factory.Find only sees layouts shown in a control.
    private static IEnumerable<IDockable> All(IRootDock root) => Docked(root).Concat((root.Windows ?? []).Select(w => w.Layout).OfType<IDockable>().SelectMany(Docked));

    private static IEnumerable<IDockable> Docked(IDockable d) => d is IDock dock ? (dock.VisibleDockables ?? []).SelectMany(Docked).Prepend(d) : [d];

    /// <summary>The editor leaves its host and the document its host, so a tab that is gone keeps neither the editor nor what it holds (the open file) reachable through the dock's tree.</summary>
    private static void Release(Document document)
    {
        if (document.Content is ContentControl host) host.Content = null;
        document.Content = null;
    }

    private void Use(IRootDock layout)
    {
        // A control can have one parent only: release the content from the layout that goes away.
        foreach (var old in All(Layout))
        {
            if (old is Tool tool)
            {
                (tool.Content as MinSizeScroller)?.Release();
                tool.Content = null;
            }
            else if (old is Document document) Release(document);
            else if (old is DocumentDock group) group.EmptyContent = null; // its parents are the old tree, which the compositor of a hidden panel still points at
        }

        // The windows of floated panels belong to the old layout: close them, or an empty one stays on screen.
        foreach (var floating in (Layout.Windows ?? []).ToList()) floating.Host?.Exit();
        Layout = layout;
        _group = null; // a group of the old layout would keep it, and the tabs it showed, reachable
        Factory.InitLayout(layout);
        DropDuplicates();
        Fill(layout);
        foreach (var group in All(layout).OfType<IDocumentDock>()) group.TabsLayout = TabsPlace;
        _control?.Layout = layout;
        RefreshHiddenStrips();
        HideFoldedSplitters();
        if (_portrait) FitPortrait(true, again: true);
    }

    private IRootDock Create(string preset = "studio")
    {
        var layout = ((StudioFactory)Factory).CreatePreset(preset);
        Factory.InitLayout(layout);
        Fill(layout);
        return layout;
    }

    private void Fill(IRootDock layout)
    {
        foreach (var dockable in All(layout))
        {
            switch (dockable)
            {
                case IToolDock side:
                    if (side.Proportion <= FoldedShare && side.CollapsedProportion > FoldedShare)
                    {
                        if (side.Id is { } sideId) _openShare[sideId] = side.CollapsedProportion;
                        side.CollapsedProportion = FoldedShare;
                    }
                    LimitWidth(side);
                    break;
                case Tool tool: tool.Title = PanelTitle(tool.Id); tool.Content = PanelHost(tool.Id, _panel(tool.Id) ?? new TextBlock { Text = tool.Title }); break;
                case Document { Id: { } id } document when Tabs.Get(id) is { } tab:
                    document.Content = null;
                    Show(document, tab);
                    Mark(document, tab);
                    break;
                case DocumentDock group:
                    group.EmptyContent = _panel("EmptyEditors");
                    if (group.Id == "Editors") group.MinHeight = Core.Commands.AppCommands.Mobile ? 120 : 0;
                    break;
            }
        }
    }
}
