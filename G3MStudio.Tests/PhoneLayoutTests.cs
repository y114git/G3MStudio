using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;
using G3MStudio.Core.Commands;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio.Tests;

/// <summary>The main window as a phone in landscape shows it: 800 x 360 with touch sizes, and a layout that came from a wider screen.</summary>
public sealed class PhoneLayoutTests
{
    private static T Named<T>(Control root, string name) where T : Control => root.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static async Task Settle(MainWindow window)
    {
        for (var i = 0; i < 4; i++)
        {
            await Task.Delay(20);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    [Fact]
    public Task ExitOnAPhoneLeavesTheAppAsItIs() => OnAPhone(window =>
    {
        var (left, was) = (0, MainWindow.LeaveApp);
        MainWindow.LeaveApp = () => left++;
        try
        {
            window.Registry.Execute("file.exit");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, left);
            Assert.NotNull(window.Workspaces.Current);
        }
        finally
        {
            MainWindow.LeaveApp = was;
        }

        return Task.CompletedTask;
    });

    [Fact]
    public Task APhoneOffersNeitherFullscreenNorWindowPlacement() => OnAPhone(async window =>
    {
        Assert.Null(window.Registry.Find("view.fullscreen"));
        window.ShowSettings(Array.IndexOf(AppCommands.SettingsPages, "files"));
        await Settle(window);
        var boxes = window.GetVisualDescendants().OfType<CheckBox>().Select(c => c.Name).ToList();
        Assert.Contains("CheckBeforeSave", boxes);
        Assert.DoesNotContain("RememberWindow", boxes);
    });

    private static Task OnAPhone(Func<MainWindow, Task> check, int width = 800, int height = 360) => HeadlessApp.Run(async () =>
    {
        using var dir = new TempDir();
        AppCommands.PretendMobile = true;
        var window = TabsWorkspaceTests.NewWindow(dir);
        try
        {
            window.Workspaces.Settings.Update(s => s with { Density = UiSizing.Touch, UiScale = 100 });
            (window.MinWidth, window.MinHeight, window.Width, window.Height) = (0, 0, width, height);
            await window.OpenAsync(Corpus.Files(Corpus.Fixtures).First());
            await Settle(window);
            await check(window);
        }
        finally
        {
            window.Workspaces.Close();
            window.Close();
            AppCommands.PretendMobile = false;
        }
    });

    [Fact]
    public Task ANarrowExplorerKeepsItsButtonRowOnOneLineInEveryLanguage() => OnAPhone(async window =>
    {
        // The share a tablet saved is too narrow for a phone: the minimum width of the panel holds.
        if (window.Docking.IsFolded("left")) window.Docking.ToggleDock("left");
        if (window.Docking.Find<Dock.Model.Core.IDock>("LeftDock") is { } left) left.Proportion = 0.1;
        foreach (var language in Loc.Current.Languages.Keys.ToList())
        {
            Loc.Current.SetLanguage(language);
            await Settle(window);
            var toggle = Named<Button>(window.Explorer, "ViewToggle");
            var label = toggle.GetVisualDescendants().OfType<TextBlock>().Single(t => t.IsEffectivelyVisible);
            var row = Assert.IsType<DockPanel>(toggle.Parent);
            Assert.Single(label.TextLayout.TextLines);
            Assert.True(label.DesiredSize.Width <= toggle.Bounds.Width + 0.5, $"{language}: {label.DesiredSize.Width} in {toggle.Bounds.Width}");
            Assert.True(toggle.Bounds.Left >= Named<Button>(window.Explorer, "CollapseAll").Bounds.Right && Named<Button>(window.Explorer, "FilterOptions").Bounds.Right <= row.Bounds.Width + 0.5, language);
        }
    });

    [Fact]
    public Task TheInspectorOpensWideEnoughForTouchControls() => OnAPhone(async window =>
    {
        if (window.Docking.IsFolded("right")) window.Docking.ToggleDock("right");
        await Settle(window);
        Assert.InRange(window.GetVisualDescendants().OfType<ToolDockControl>().Single(d => d.DataContext is Dock.Model.Core.IDock { Id: "RightDock" }).Bounds.Width, 215, 320);
    });

    [Fact]
    public Task AnEditorTabIsNoTallerThanItsSizeAndAFieldCentresItsText() => OnAPhone(async window =>
    {
        OpenFont(window);
        await Settle(window);
        var tab = window.GetVisualDescendants().OfType<DocumentTabStripItem>().First();
        Assert.True(tab.Bounds.Height <= 41, $"tab {tab.Bounds.Height}");
        var box = Named<TextBox>(window.Explorer, "FilterBox");
        var text = box.GetVisualDescendants().OfType<TextPresenter>().Single();
        var middle = text.TranslatePoint(new Point(0, text.Bounds.Height / 2), box)!.Value.Y;
        Assert.Equal(box.Bounds.Height / 2, middle, 1.5);
    });

    [Fact]
    public Task TheFontTabScrollsAsOnePageUntilTheWindowIsTall() => OnAPhone(async window =>
    {
        OpenFont(window);
        await Settle(window);
        var export = Named<Button>(window, "FontExportFnt");
        var scrollers = export.GetVisualAncestors().OfType<ScrollViewer>().Where(s => s.Extent.Height > s.Viewport.Height + 1).ToList();
        var page = Assert.Single(scrollers);
        // The strip at the right edge is the page's own, so a swipe there is never taken by the glyph list.
        Assert.True(Named<ListBox>(window, "FontGlyphs").TranslatePoint(new Point(Named<ListBox>(window, "FontGlyphs").Bounds.Width, 0), page)!.Value.X <= page.Bounds.Width - 30);
        export.BringIntoView();
        await Settle(window);
        var top = export.TranslatePoint(default, page)!.Value.Y;
        Assert.InRange(top, 0, page.Bounds.Height - export.Bounds.Height + 1);

        window.Height = 1000;
        await Settle(window);
        Assert.True(Named<GridSplitter>(window, "PropertySplitter").IsVisible);
        Assert.True(page.Extent.Height <= page.Viewport.Height + 1, "a tall tab splits the room instead");
    });

    [Theory]
    [InlineData(360, 800)]
    [InlineData(800, 360)]
    public Task EveryKindOfResourceOpensWithoutBuildingTheRowsOfAFoldedExplorer(int width, int height) => OnAPhone(async window =>
    {
        if (!window.Docking.IsFolded("left")) window.Docking.ToggleDock("left");
        if (!window.Docking.IsFolded("bottom")) window.Docking.ToggleDock("bottom");
        await Settle(window);
        var workspace = window.Workspaces.Current!;
        var list = Named<ListBox>(window.Explorer, "List");
        var (opened, built) = ("", 0);
        list.ContainerPrepared += (_, _) => built++;
        foreach (var type in ResourceTypes.All.Where(t => !t.IsData))
        {
            if (type.Items(workspace.Data)?.Select(ResourceTypes.NameOf).LastOrDefault(n => n.Length > 0) is not { } name) continue;
            built = 0;
            window.Docking.OpenTab("resource", ResourceTypes.KeyOf(type.Key, name), false);
            await Settle(window);
            opened = name;
            Assert.True(built < 100, $"{type.Key}: {built} rows built for {list.ItemCount} entries");
        }

        Assert.True(list.ItemCount > 200, $"{list.ItemCount} rows are too few to tell");
        window.Docking.ToggleDock("left");
        await Settle(window);
        Assert.Equal(opened, (list.SelectedItem as ExplorerRow)?.Text);
        Assert.True(list.ContainerFromIndex(list.SelectedIndex) is not null, $"row {list.SelectedIndex} of {list.ItemCount} is not on screen, the list is at {list.Scroll?.Offset.Y} with {list.Bounds.Height} of height"); // opened, the panel shows the entry
    }, width, height);

    [Fact]
    public Task AnOpenBottomPanelLeavesTheEditorRoom() => OnAPhone(async window =>
    {
        window.Docking.OpenTab("code", ResourceTypes.KeyOf("code", window.Workspaces.Current!.Data.Code[0].Name.Content!), false);
        if (window.Docking.IsFolded("bottom")) window.Docking.ToggleDock("bottom");
        var bottom = window.Docking.Find<Dock.Model.Core.IDock>("BottomDock");
        Assert.NotNull(bottom);
        bottom.Proportion = 0.95; // a share saved on a tablet
        await Settle(window);
        Assert.False(window.Docking.IsFolded("bottom"));
        var editor = window.GetVisualDescendants().OfType<G3MStudio.Editor.CodeEditorTab>().Single();
        Assert.True(editor.Bounds.Height >= 60, $"{editor.Bounds}");
    }, 800, 360);

    [Fact]
    public Task TheCodeButtonsKeepToOneRowWhileTheTabIsLow() => OnAPhone(async window =>
    {
        window.Docking.OpenTab("code", ResourceTypes.KeyOf("code", window.Workspaces.Current!.Data.Code[0].Name.Content!), false);
        await Settle(window);
        var row = Named<ScrollViewer>(window, "ToolbarSlide");
        var buttons = row.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
        Assert.Single(buttons.Select(b => b.Bounds.Top).Distinct());
        Assert.True(row.Extent.Width > row.Viewport.Width, "the row slides");

        window.Height = 1000;
        await Settle(window);
        Assert.True(row.Extent.Width <= row.Viewport.Width + 1, "a tall tab wraps them");
    }, 640, 360);

    [Fact]
    public Task AMessageUnderTheCodeButtonsTakesNoWidthFromThem() => OnAPhone(async window =>
    {
        window.Docking.OpenTab("code", ResourceTypes.KeyOf("code", window.Workspaces.Current!.Data.Code[0].Name.Content!), false);
        await Settle(window);
        var row = Named<ScrollViewer>(window, "ToolbarSlide");
        var width = row.Bounds.Width;
        var tab = window.GetVisualDescendants().OfType<G3MStudio.Editor.CodeEditorTab>().Single();
        tab.Editor.Text = "vspeed( = 86;";
        tab.Apply();
        await Settle(window);
        Assert.True(Named<Button>(window, "CopyDetails").IsEffectivelyVisible);
        Assert.Equal(width, row.Bounds.Width, 1.0);
    });

    [Fact]
    public Task SidePanelsAtTheirNarrowestDoNotSlideSideways() => OnAPhone(async window =>
    {
        foreach (var (side, dock) in (ReadOnlySpan<(string, string)>)[("left", "LeftDock"), ("right", "RightDock")])
        {
            if (window.Docking.IsFolded(side)) window.Docking.ToggleDock(side);
            window.Docking.Find<Dock.Model.Core.IDock>(dock)!.Proportion = 0.05;
        }

        await Settle(window);
        var hosts = window.GetVisualDescendants().OfType<G3MStudio.Docking.MinSizeScroller>().Where(h => h.IsEffectivelyVisible).ToList();
        Assert.True(hosts.Count >= 2, $"{hosts.Count} panels");
        Assert.All(hosts, h => Assert.True(((ScrollViewer)h.Child!).HorizontalScrollBarVisibility == Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, $"{h.Bounds}"));
    });

    [Fact]
    public Task TheSettingsSearchSharesTheRowOfTheButtonsWhileThePageIsLow() => OnAPhone(async window =>
    {
        window.ShowSettings();
        await Settle(window);
        double Top(string name) => Named<Control>(window, name).TranslatePoint(default, window)!.Value.Y;
        Assert.Equal(Top("SettingsClose"), Top("SettingsSearch"), 6.0);
        window.Height = 1000;
        await Settle(window);
        Assert.True(Top("SettingsSearch") > Top("SettingsClose") + 30);
        window.Height = 360;
        await Settle(window);
        Assert.Equal(Top("SettingsClose"), Top("SettingsSearch"), 6.0);

        // At no height between the two does the page switch back and forth.
        var layout = Named<ListBox>(window, "SettingsNav").GetVisualParent<DockPanel>()!;
        var sizes = 0;
        layout.SizeChanged += (_, _) => sizes++;
        for (var height = 420; height <= 640; height += 8)
        {
            window.Height = height;
            await Settle(window);
            sizes = 0;
            layout.InvalidateMeasure();
            await Settle(window);
            Assert.Equal(0, sizes);
            Assert.Equal(layout.Bounds.Height + layout.Margin.Top < UiSizing.OnePageBelow, Math.Abs(Top("SettingsClose") - Top("SettingsSearch")) < 6);
        }
    });

    [Fact]
    public Task ADialogKeepsItsLeastHeightAndScrollsSoItsRowsNeverOverlap() => OnAPhone(async window =>
    {
        var dialog = new RoomOrderWindow(window.Workspaces.Current!);
        dialog.Show();
        try
        {
            (dialog.MinHeight, dialog.Width, dialog.Height) = (0, 760, 310);
            await Settle(window);
            dialog.UpdateLayout();
            var (list, up) = (Named<ListBox>(dialog, "RoomOrderList"), Named<Button>(dialog, "RoomOrderUp"));
            Assert.True(list.TranslatePoint(new Point(0, list.Bounds.Height), dialog)!.Value.Y <= up.TranslatePoint(default, dialog)!.Value.Y);
            Assert.True(list.GetVisualAncestors().OfType<ScrollViewer>().First() is { } page && page.Extent.Height > page.Viewport.Height, "the page scrolls");
        }
        finally
        {
            dialog.Close();
        }
    });

    [Fact]
    public Task TheChosenTabStaysInViewWhenThePhoneIsTurned() => OnAPhone(async window =>
    {
        foreach (var code in window.Workspaces.Current!.Data.Code.Take(6)) window.Docking.OpenTab("code", ResourceTypes.KeyOf("code", code.Name.Content!), false);
        await Settle(window);
        (window.Width, window.Height) = (360, 800);
        await Settle(window);
        var chosen = window.GetVisualDescendants().OfType<DocumentTabStripItem>().Single(t => t.IsSelected);
        var strip = chosen.FindAncestorOfType<ScrollViewer>()!;
        Assert.InRange(chosen.TranslatePoint(default, strip)!.Value.X, -0.5, strip.Bounds.Width - Math.Min(chosen.Bounds.Width, strip.Bounds.Width) + 0.5);
    });

    [Fact]
    public Task ARoomHeldUprightHasItsListUnderTheCanvasAndBesideItWhenTurned() => OnAPhone(async window =>
    {
        window.Docking.OpenTab("resource", ResourceTypes.KeyOf("rooms", window.Workspaces.Current!.Data.Rooms[0].Name.Content!), false);
        await Settle(window);
        var room = window.GetVisualDescendants().OfType<G3MStudio.Editor.RoomPreview>().Single();
        var search = Named<TextBox>(room, "RoomElementSearch");
        Rect Place(Control c) => new(c.TranslatePoint(default, room)!.Value, c.Bounds.Size);
        for (var turn = 0; turn < 2; turn++)
        {
            Assert.True(Place(room.View) is { Width: > 220, Height: >= 199 } && Place(search).Top >= Place(room.View).Bottom, $"upright: canvas {Place(room.View)}, list {Place(search)}");
            (window.Width, window.Height) = (1280, 560);
            await Settle(window);
            Assert.True(Place(search).Left >= Place(room.View).Right, $"turned: canvas {Place(room.View)}, list {Place(search)}");
            (window.Width, window.Height) = (360, 800);
            await Settle(window);
        }
    }, 360, 800);

    [Fact]
    public Task SideDocksThatLeftTheEditorAStripGoBackToTheirDefaultWidths() => OnAPhone(async window =>
    {
        window.Docking.Find<Dock.Model.Core.IDock>("LeftDock")!.Proportion = window.Docking.Find<Dock.Model.Core.IDock>("RightDock")!.Proportion = 0.45;
        (window.Width, window.Height) = (360, 800);
        await Settle(window);
        (window.Width, window.Height) = (800, 360);
        await Settle(window);
        Assert.True(window.GetVisualDescendants().OfType<DocumentControl>().Single().Bounds.Width > 250);
    });

    private static void OpenFont(MainWindow window) =>
        window.Docking.OpenTab("resource", ResourceTypes.KeyOf("fonts", window.Workspaces.Current!.Data.Fonts[0].Name.Content!), false);
}
