using Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using G3MStudio.Core.Settings;

namespace G3MStudio.Docking;

/// <summary>Folding the docks: a fold gives a dock a share of 0 and keeps its old share for opening it again.</summary>
public sealed partial class StudioDock
{
    private static readonly string[] DockIds = ["LeftDock", "RightDock", "BottomDock"];

    private static string DockOf(string side) => side switch { "left" => "LeftDock", "right" => "RightDock", _ => "BottomDock" };

    /// <summary>Share a folded dock keeps; the chevron buttons of the window sit over this strip.</summary>
    public const double FoldedShare = 0.0;

    /// <summary>Narrowest a panel can be dragged (see <see cref="UiSizing.MinPanelWidth"/>); a new value applies to the open side docks at once.</summary>
    public double MinPanelWidth
    {
        get;
        set
        {
            if (Math.Abs(field - value) < 0.5) return;
            field = value;
            foreach (var side in Sides)
                if (SideOf(side) is { } dock) LimitWidth(dock);
        }
    } = UiSizing.MinPanelWidth(null);

    /// <summary>Smallest a floating panel window and a bottom dock can be; below it the panel scrolls (see <see cref="PanelHost"/>). A bottom dock needs its header, its tab strip and room for the content between them, or the chrome overlaps.</summary>
    public const double MinFloatWidth = 320, MinFloatHeight = 220, MinBottomHeight = 140;

    // A panel is never squeezed below this size: a smaller space scrolls it. The reference needs room for its list beside the detail text.
    // The others take a little less than the narrowest dock, whose borders belong to its width: at that width nothing is out of view.
    private static MinSizeScroller PanelHost(string? id, Control panel) => id == "Reference" ? new MinSizeScroller(panel, 360, 220) : new MinSizeScroller(panel, UiSizing.MinPanelWidth(null) - (Core.Commands.AppCommands.Mobile ? 28 : 8), 160);

    // The panel of the library rewrites CollapsedProportion on its own layout passes, so the share a dock had before its fold is kept here too.
    private readonly Dictionary<string, double> _openShare = [];

    /// <summary>Notes the share of every open side dock: a dock that loses its last panel leaves the layout and comes back with this share, not the default.</summary>
    private void RememberShares()
    {
        // The strip of an auto-hide panel takes room, so the library renormalises the shares: with one showing, the share noted before it is the truer one.
        if (_portrait || Roots().Any(r => (r.LeftPinnedDockables?.Count ?? 0) + (r.RightPinnedDockables?.Count ?? 0) + (r.TopPinnedDockables?.Count ?? 0) + (r.BottomPinnedDockables?.Count ?? 0) > 0)) return;
        foreach (var dock in All(Layout).OfType<IToolDock>())
            if (dock.Proportion > FoldedShare && dock.Id is { } id && DockIds.Contains(id)) _openShare[id] = dock.Proportion;
    }

    // A dock that comes back from hide or auto-hide gets the share it had, which the library has renormalised in between.
    private void ReapplyShare(IToolDock? dock)
    {
        if (_portrait || dock?.Id is not { } id || dock.Proportion <= FoldedShare || !_openShare.TryGetValue(id, out var share) || Math.Abs(share - dock.Proportion) < 0.0005) return;
        dock.Proportion = dock.CollapsedProportion = share;
        Balance();
    }

    // The docked dock of a side. A floating window keeps a copy of the dock its panel left, with the same id, so only the docked tree counts; a dock made by a drop
    // (no id, or another one) is found by its alignment and given the standard id, which the rest of the fold logic keys on.
    private IToolDock? SideOf(string side)
    {
        var id = DockOf(side);
        var alignment = side switch { "left" => Alignment.Left, "right" => Alignment.Right, _ => Alignment.Bottom };
        var docks = Docked(Layout).OfType<IToolDock>().ToList();
        var dock = docks.FirstOrDefault(d => d.Id == id) ?? docks.FirstOrDefault(d => d.Alignment == alignment && !DockIds.Contains(d.Id ?? ""));
        if (dock is not null && dock.Id != id) dock.Id = id;
        return dock;
    }

    /// <summary>A side without a dock (all its panels float) takes no room, so it counts as folded.</summary>
    public bool IsFolded(string side) => SideOf(side) is not { } dock || dock.Proportion <= FoldedShare;

    /// <summary>Folds the dock of a side ("left", "right", "bottom") to nothing, or gives it back the share it had.</summary>
    public void ToggleDock(string side)
    {
        if (SideOf(side) is not { } dock) return;
        if (dock.Proportion > FoldedShare && FoldAway(dock, () => Apply(dock))) return;
        Apply(dock);
    }

    /// <summary>The default layout of a short window: the bottom dock starts folded so the editors keep the height. A layout the user saved is not passed through here.</summary>
    public void FoldBottomForHeight(double layoutHeight)
    {
        if (layoutHeight > 0 && layoutHeight < UiSizing.FoldBottomBelow && SideOf("bottom") is { } dock && dock.Proportion > FoldedShare) Apply(dock);
    }

    /// <summary>The default layout of a narrow touch screen: the Inspector starts folded so the editor keeps the width; it opens from its edge button.</summary>
    public void FoldRightForWidth(double layoutWidth)
    {
        if (layoutWidth <= 0 || layoutWidth >= UiSizing.FoldInspectorBelow || SideOf("right") is not { } dock || dock.Proportion <= FoldedShare) return;
        Apply(dock);
        // The Explorer takes some of the room, so its toolbar keeps touch-sized buttons on one line.
        if (SideOf("left") is not { } left || left.Proportion <= FoldedShare) return;
        left.Proportion = left.CollapsedProportion = UiSizing.NarrowExplorerShare;
        Balance();
    }

    // A portrait phone shows one thing at a time: the side docks fold, and one opened from its edge button covers most of the editor like a drawer.
    private const double MaxSideShares = 0.75, UprightBottomShare = 0.3;
    private bool _portrait;
    private double _drawerShare = UiSizing.DrawerShare;
    private string[] _landscapeOpen = [];
    private static readonly string[] Sides = ["left", "right"];

    /// <summary>
    /// Folds the side docks when a phone or tablet turns to portrait and gives back the ones that were open when it turns back.
    /// <paramref name="again"/> folds a new layout that came in while the screen stayed in portrait, as if the screen had just turned.
    /// </summary>
    public void FitPortrait(bool portrait, bool again = false, double width = 0)
    {
        // A tablet's drawer keeps the width of a phone's, so the editor still shows beside it.
        if (width > 0) _drawerShare = Math.Min(UiSizing.DrawerShare, UiSizing.DrawerWidth / width);
        if (again && portrait) _portrait = false;
        if (portrait == _portrait) return;
        if (portrait) _landscapeOpen = [.. Sides.Where(s => !IsFolded(s))];
        _portrait = portrait;
        // Shares noted while a narrow screen stretched the docks to their least widths would leave the editor a strip: the default ones are used then.
        if (!portrait && _landscapeOpen.Sum(s => _openShare.GetValueOrDefault(DockOf(s))) > MaxSideShares)
            foreach (var side in Sides) _openShare.Remove(DockOf(side));
        foreach (var side in Sides)
        {
            if (SideOf(side) is not { } dock) continue;
            if (portrait && dock.Proportion > FoldedShare) _openShare[dock.Id ?? ""] = dock.Proportion;
            var open = !portrait && _landscapeOpen.Contains(side);
            dock.Proportion = dock.CollapsedProportion = open ? _openShare.GetValueOrDefault(dock.Id ?? "", DefaultShare(dock.Id)) : FoldedShare;
            LimitWidth(dock);
        }

        // The least height of the bottom dock is a large share of a phone on its side; held upright the editor gets that room back.
        if (portrait && SideOf("bottom") is { Proportion: > UprightBottomShare } bottom) bottom.Proportion = bottom.CollapsedProportion = UprightBottomShare;
        Balance();
        Changed?.Invoke();
    }

    // The drawer closes once a resource opens, so the editor shows it.
    private void CloseDrawers()
    {
        if (!_portrait) return;
        foreach (var side in Sides)
            if (SideOf(side) is { } dock && dock.Proportion > FoldedShare) Apply(dock);
    }

    private void Apply(IToolDock dock)
    {
        var drawer = _portrait && dock.Alignment is Alignment.Left or Alignment.Right;
        if (dock.Proportion <= FoldedShare)
        {
            dock.Proportion = dock.CollapsedProportion = drawer ? _drawerShare : _openShare.GetValueOrDefault(dock.Id ?? "", dock.CollapsedProportion > FoldedShare ? dock.CollapsedProportion : DefaultShare(dock.Id));
            if (drawer && SideOf(dock.Alignment == Alignment.Left ? "right" : "left") is { } other && other.Proportion > FoldedShare) Apply(other);
        }
        else
        {
            if (!drawer) _openShare[dock.Id ?? ""] = dock.Proportion; // a drawer's share is not the one the side has in landscape
            dock.CollapsedProportion = FoldedShare;
            dock.Proportion = FoldedShare;
        }

        LimitWidth(dock);
        Balance();
        FoldMotion(dock);
        Changed?.Invoke();
    }

    // A folded dock must be able to shrink to nothing, so only an open side dock keeps the minimum.
    private void LimitWidth(IToolDock dock)
    {
        var open = dock.Proportion > FoldedShare;
        dock.MinWidth = dock.Alignment is Alignment.Left or Alignment.Right && open ? MinPanelWidth : 0;
        // A phone on its side has no room for the editors and the desktop minimum: both keep less, and neither is squeezed away.
        dock.MinHeight = dock.Alignment is Alignment.Bottom && open ? Core.Commands.AppCommands.Mobile ? 100 : MinBottomHeight : 0;
    }

    // On phones and tablets a splitter beside a folded dock would waste a border column or row beside the editor.
    private void HideFoldedSplitters()
    {
        if (!Core.Commands.AppCommands.Mobile || _control is null) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_control is null) return;
            foreach (var panel in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(_control).OfType<Dock.Controls.ProportionalStackPanel.ProportionalStackPanel>())
            {
                for (var i = 0; i < panel.Children.Count; i++)
                {
                    if (panel.Children[i] is not Dock.Controls.ProportionalStackPanel.ProportionalStackPanelSplitter splitter) continue;
                    var prevFolded = i > 0 && panel.Children[i - 1].DataContext is IToolDock prev && prev.Proportion <= FoldedShare;
                    var nextFolded = i + 1 < panel.Children.Count && panel.Children[i + 1].DataContext is IToolDock next && next.Proportion <= FoldedShare;
                    splitter.IsVisible = !prevFolded && !nextFolded;
                }
            }
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    // The library scales the shares to their sum, which would drift the side docks on each fold; the centre takes what the side docks leave.
    private void Balance()
    {
        if (Find<IDock>("Centre") is { } centre && SideOf("left") is { } left && SideOf("right") is { } right) centre.Proportion = Math.Max(0.1, 1 - left.Proportion - right.Proportion);
        if (Find<IDock>("Editors") is { } editors && SideOf("bottom") is { } bottom) editors.Proportion = Math.Max(0.1, 1 - bottom.Proportion);
    }

    private static double DefaultShare(string? id) => id switch { "LeftDock" => UiSizing.ExplorerShare, "RightDock" => UiSizing.InspectorShare, _ => UiSizing.BottomShare };

    /// <summary>True when every dock is folded.</summary>
    public bool AllFolded => DockIds.All(id => IsFolded(Side(id)));

    private static string Side(string id) => id[..^4].ToLowerInvariant();

    /// <summary>Folds all docks, or opens them all when every one is folded (and opens all when only some are folded).</summary>
    public void ToggleAll()
    {
        var fold = DockIds.Any(id => !IsFolded(Side(id)));
        foreach (var id in DockIds.Where(id => IsFolded(Side(id)) != fold)) ToggleDock(Side(id));
    }

    /// <summary>Opens every panel in its dock and gives every folded dock its share back.</summary>
    public void ShowAll()
    {
        foreach (var id in DockIds)
            if (IsFolded(Side(id))) ToggleDock(Side(id));
        foreach (var panel in Panels) ShowPanel(panel);
    }

    /// <summary>Back to the default placement; every panel returns, none is lost. Open editors stay (design/shell.md section 10 item 7).</summary>
    public void Reset()
    {
        var tabs = Tabs.Tabs.ToList();
        Use(Create());
        foreach (var tab in tabs) AddDocument(tab, Group());
    }
}
