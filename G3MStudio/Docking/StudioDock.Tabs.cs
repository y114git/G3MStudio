using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.Avalonia.Controls;

namespace G3MStudio.Docking;

/// <summary>Closing, pinning and splitting editor tabs.</summary>
public sealed partial class StudioDock
{
    /// <summary>Asked before a tab closes by the user: false holds the close back (the owner asks, then closes the tab again). Closes of a whole group (Close All) skip it.</summary>
    public Func<string, bool>? CloseGuard { get; set; }

    /// <summary>Closes a tab; <paramref name="immediate"/> skips the close guard and the fade, for a tab whose resource is gone.</summary>
    public void CloseTab(string id, bool immediate = false)
    {
        if (DocumentOf(id) is not { } doc) return;
        if (immediate) CloseNow(doc);
        else Factory.CloseDockable(doc);
    }

    /// <summary>Closes every tab that is not pinned.</summary>
    public void CloseAll()
    {
        foreach (var doc in Documents().Where(d => Tabs.Get(d.Id)?.Pinned != true).ToList()) CloseNow(doc);
    }

    /// <summary>Closes every tab that is not pinned except the one named.</summary>
    public void CloseOthers(string keep)
    {
        foreach (var doc in Documents().Where(d => d.Id != keep && Tabs.Get(d.Id)?.Pinned != true).ToList()) CloseNow(doc);
    }

    /// <summary>Where the tabs of every editor group sit; groups made later follow it.</summary>
    public DocumentTabLayout TabsPlace { get; private set; } = DocumentTabLayout.Top;

    private double _tabListWidth = 170;

    /// <summary>Puts the tabs of all editor groups along the top or as a list at a side, <paramref name="width"/> pixels wide.</summary>
    public void SetTabList(DocumentTabLayout place, double width)
    {
        width = Math.Clamp(width, 80, 400);
        if (place == TabsPlace && width == _tabListWidth) return;
        TabsPlace = place;
        _tabListWidth = width;
        foreach (var group in Groups()) group.TabsLayout = place;
        FitTabLists();
    }

    /// <summary>The little picture at the start of an editor tab (see <see cref="SetTabIcons"/>); null leaves that tab without one.</summary>
    public Func<G3MStudio.Core.Workspace.TabInfo, Avalonia.Controls.Control?>? TabIcon { get; set; }

    private bool _tabIcons;

    /// <summary>The colours changed: the tab pictures are made again.</summary>
    public void RefreshTabIcons()
    {
        if (_tabIcons) FitTabLists();
    }

    public void SetTabIcons(bool on)
    {
        if (on == _tabIcons) return;
        _tabIcons = on;
        FitTabLists();
    }

    private bool _stripsHidden;

    /// <summary>Hides the tab strips of the editor groups. They stay hidden only while the Open Editors panel is on screen, so the tabs can never be lost.</summary>
    public void SetTabsHidden(bool hidden)
    {
        if (hidden == TabsHidden) return;
        TabsHidden = hidden;
        RefreshHiddenStrips();
        Changed?.Invoke(); // the box of the Open Editors panel follows the setting
    }

    /// <summary>The choice to hide the tab strips; they are hidden only while the Open Editors panel is on screen.</summary>
    public bool TabsHidden { get; private set; }

    // A hidden strip is not measured or drawn and has no pictures; it keeps its tab controls (the dock builds them), and the panel list shares the one list of tabs.
    private void RefreshHiddenStrips()
    {
        var hide = TabsHidden && Find<IDockable>(OpenEditorsId) is not null;
        if (hide == _stripsHidden) return;
        _stripsHidden = hide;
        FitTabLists();
    }

    /// <summary>Panel id of the Open Editors list.</summary>
    public const string OpenEditorsId = "OpenEditors";

    /// <summary>The open tabs, group by group in tab order, with the title each shows.</summary>
    public IEnumerable<(G3MStudio.Core.Workspace.TabInfo Tab, string Title)> OpenTabs() => Groups().SelectMany(g => g.VisibleDockables ?? []).OfType<Document>()
        .SelectMany(d => Tabs.Get(d.Id) is { } tab ? new[] { (tab, d.Title ?? "") } : []);

    /// <summary>Brings a tab to the front of its group, wherever the group is.</summary>
    public void ShowTab(string id)
    {
        if (DocumentOf(id) is not { } doc) return;
        Activate(doc);
        Raise(doc);
    }

    // A strip is built again for a new layout, so fit them once that is done.
    private void FitTabLists() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (_control is null) return;
        foreach (var strip in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(_control).OfType<Dock.Avalonia.Controls.DocumentTabStrip>()) FitTabList(strip);
    }, Avalonia.Threading.DispatcherPriority.Loaded);

    internal void FitTabList(Dock.Avalonia.Controls.DocumentTabStrip strip)
    {
        var list = Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<Dock.Avalonia.Controls.DocumentControl>(strip)?.DataContext is IDocumentDock { TabsLayout: not DocumentTabLayout.Top };
        strip.IsVisible = !_stripsHidden;
        strip.Width = list ? _tabListWidth : double.NaN;
        strip.Classes.Set("tabList", list);
        // Room for the close button, the picture and the padding of a tab.
        strip.Resources["Tab.ListTextMax"] = Math.Max(20, _tabListWidth - (_tabIcons ? 80 : 56));
        // Off leaves the template of the theme alone: a strip without one shows the dockable as text.
        if (_tabIcons && !_stripsHidden) strip.IconTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<IDockable>((dockable, _) => dockable?.Id is { } id && Tabs.Get(id) is { } tab ? TabIcon?.Invoke(tab) : null);
        else strip.ClearValue(Dock.Avalonia.Controls.DocumentTabStrip.IconTemplateProperty);
    }

    public void SetPinned(string id, bool pinned)
    {
        Tabs.SetPinned(id, pinned);
        if (DocumentOf(id) is not { Owner: IDock group } doc || Tabs.Get(id) is not { } tab) return;
        Mark(doc, tab);
        // Pinned tabs sit first in the strip (design/shell.md 9.1).
        Factory.RemoveDockable(doc, false);
        var items = group.VisibleDockables ?? [];
        var index = pinned ? items.Count(d => Tabs.Get(d.Id ?? "")?.Pinned == true) : items.Count;
        Factory.InsertDockable(group, doc, index);
        Activate(doc);
        Changed?.Invoke();
    }

    /// <summary>Builds the editor of a tab again in its host, so texts that were read once (a language change) are read anew.</summary>
    public void Rebuild(string id)
    {
        if (DocumentOf(id) is { } doc && Tabs.Get(id) is { } tab) Show(doc, tab);
    }

    public void KeepOpen(string id)
    {
        Tabs.KeepOpen(id);
        if (DocumentOf(id) is { } doc && Tabs.Get(id) is { } tab) Mark(doc, tab);
        Changed?.Invoke();
    }

    /// <summary>Moves the tab into a new group beside its group; ignored beyond <see cref="MaxGroups"/> groups.</summary>
    public void SplitTab(string id, DockOperation side)
    {
        if (DocumentOf(id) is not { Owner: IDock from } doc || from.VisibleDockables?.Count < 2 || Groups().Count() >= MaxGroups) return;
        // SplitToDock wraps a dockable in a plain proportional dock; handing it an empty group makes the group the sibling.
        var group = new DocumentDock { CanCreateDocument = false, TabsLayout = TabsPlace, VisibleDockables = Factory.CreateList<IDockable>() };
        Factory.SplitToDock(from, group, side);
        Factory.MoveDockable(from, group, doc, null);
        Activate(doc);
    }
}
