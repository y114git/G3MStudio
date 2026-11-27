using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;
using Dock.Controls.ProportionalStackPanel;
using Dock.Model.Controls;
using G3MStudio.Docking;

namespace G3MStudio.Tests;

public sealed class DockFoldSizeTests
{
    private static Task Run(Action<StudioDock, Window> test) => HeadlessApp.Run(() =>
    {
        var dock = new StudioDock(editor: tab => new TextBlock { Text = tab.Key });
        var control = new DockControl();
        dock.Attach(control);
        var window = new Window { Width = 1000, Height = 700, Content = control };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try { test(dock, window); }
        finally { window.Close(); }
    });

    private static ToolDockControl View(Window window, string id) => window.GetVisualDescendants().OfType<ToolDockControl>().First(c => (c.DataContext as IToolDock)?.Id == id);

    // Drags the splitter next to the dock with the pointer, like a user does.
    private static void Drag(Window window, string id, double dx, double dy)
    {
        var view = View(window, id);
        var box = new Rect(view.TranslatePoint(default, window)!.Value, view.Bounds.Size).Inflate(8);
        var splitter = window.GetVisualDescendants().OfType<ProportionalStackPanelSplitter>().First(s => box.Contains(s.TranslatePoint(new Point(s.Bounds.Width / 2, s.Bounds.Height / 2), window)!.Value) && !new Rect(view.TranslatePoint(default, window)!.Value, view.Bounds.Size).Deflate(2).Contains(s.TranslatePoint(new Point(s.Bounds.Width / 2, s.Bounds.Height / 2), window)!.Value));
        var from = splitter.TranslatePoint(new Point(splitter.Bounds.Width / 2, splitter.Bounds.Height / 2), window)!.Value;
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(from + new Point(dx / 2, dy / 2));
        window.MouseMove(from + new Point(dx, dy));
        window.MouseUp(from + new Point(dx, dy), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    [Theory]
    [InlineData("LeftDock", "left", 120, 0)]
    [InlineData("RightDock", "right", -120, 0)]
    [InlineData("BottomDock", "bottom", 0, -100)]
    public Task ADraggedSizeSurvivesFoldingAndOpening(string id, string side, double dx, double dy) => Run((dock, window) =>
    {
        var before = View(window, id).Bounds;
        Drag(window, id, dx, dy);
        var dragged = View(window, id).Bounds;
        Assert.NotEqual(before.Width + before.Height, dragged.Width + dragged.Height);
        dock.ToggleDock(side);
        Dispatcher.UIThread.RunJobs();
        Assert.True(dock.IsFolded(side));
        dock.ToggleDock(side);
        Dispatcher.UIThread.RunJobs();
        var after = View(window, id).Bounds;
        Assert.Equal(dragged.Width, after.Width, 3);
        Assert.Equal(dragged.Height, after.Height, 3);
    });
    [Fact]
    public Task TheDraggedSharesSurviveAWindowResizeToggleAllAndASaveAndRestore() => Run((dock, window) =>
    {
        Drag(window, "LeftDock", 100, 0);
        var share = dock.Find<IToolDock>("LeftDock")!.Proportion;
        dock.ToggleAll();
        window.Width = 800;
        Dispatcher.UIThread.RunJobs();
        var json = dock.Save();
        dock.ToggleAll();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(share, dock.Find<IToolDock>("LeftDock")!.Proportion, 1); // the panel may trim it a little to the narrower window
        dock.ToggleAll();
        dock.Restore(json);
        Dispatcher.UIThread.RunJobs();
        Assert.True(dock.AllFolded);
        dock.ToggleDock("left");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(share, dock.Find<IToolDock>("LeftDock")!.Proportion, 1);
    });
    [Theory]
    [InlineData("hide")]
    [InlineData("pin")]
    [InlineData("float")]
    public Task ADockKeepsItsDraggedShareWhenItsPanelsLeaveAndReturn(string how) => Run((dock, window) =>
    {
        Drag(window, "LeftDock", 100, 0);
        var wide = View(window, "LeftDock").Bounds.Width;
        var panels = dock.Find<IToolDock>("LeftDock")!.VisibleDockables!.OfType<Dock.Model.Avalonia.Controls.Tool>().ToList();
        foreach (var panel in panels)
        {
            if (how == "hide") dock.Factory.HideDockable(panel);
            else if (how == "pin") dock.Factory.PinDockable(panel);
            else dock.Factory.FloatDockable(panel);
            Dispatcher.UIThread.RunJobs();
        }

        foreach (var panel in panels)
        {
            if (how == "float") dock.DockHome(panel);
            else dock.ShowPanel(panel.Id!);
            Dispatcher.UIThread.RunJobs();
        }

        Assert.InRange(View(window, "LeftDock").Bounds.Width, wide - 8, wide + 8); // the auto-hide strip takes a few pixels
    });
}

