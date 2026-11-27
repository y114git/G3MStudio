using Avalonia.Controls;
using Avalonia.Threading;
using Dock.Avalonia.Controls;
using Dock.Model.Core;
using G3MStudio.Docking;

namespace G3MStudio.Tests;

public sealed class DockRevealTests
{
    private static Task Run(Action<StudioDock> test) => HeadlessApp.Run(() =>
    {
        var dock = new StudioDock(editor: tab => new TextBlock { Text = tab.Key });
        var control = new DockControl();
        dock.Attach(control);
        var window = new Window { Width = 1000, Height = 700, Content = control };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try { test(dock); }
        finally
        {
            foreach (var floating in (dock.Layout.Windows ?? []).ToList()) floating.Host?.Exit();
            window.Close();
        }
    });

    private static int Count(StudioDock dock, string id) =>
        dock.Layout.Windows!.Select(w => (IDockable)w.Layout!).Prepend(dock.Layout).Sum(root => Walk(root).Count(d => d.Id == id && d is not IDock));

    private static IEnumerable<IDockable> Walk(IDockable d) => d is IDock dk ? (dk.VisibleDockables ?? []).SelectMany(Walk).Prepend(d) : [d];

    private static void Expect(StudioDock dock, string id)
    {
        Assert.Equal(1, Count(dock, id));
        var panel = dock.Find<IDockable>(id)!;
        Assert.Same(panel, ((IDock)panel.Owner!).ActiveDockable);
    }

    [Fact]
    public Task AMovedPanelIsFoundInItsNewDockAndSelected() => Run(dock =>
    {
        var usages = dock.Find<IDockable>("Usages")!;
        dock.Factory.MoveDockable((IDock)usages.Owner!, dock.Find<IDock>("LeftDock")!, usages, null);
        dock.Factory.SetActiveDockable(dock.Find<IDockable>("Explorer")!);
        dock.ShowPanel("Usages");
        Assert.Equal("LeftDock", dock.Find<IDockable>("Usages")!.Owner!.Id);
        Expect(dock, "Usages");
    });

    [Fact]
    public Task AnAutoHiddenPanelReturnsToItsDockInsteadOfBeingCreatedAgain() => Run(dock =>
    {
        dock.Factory.PinDockable(dock.Find<IDockable>("Usages")!);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, Count(dock, "Usages"));
        dock.ShowPanel("Usages");
        Expect(dock, "Usages");
        Assert.Empty(dock.Layout.BottomPinnedDockables ?? []);
    });

    [Fact]
    public Task AHiddenPanelIsRestoredInItsLastDock() => Run(dock =>
    {
        var usages = dock.Find<IDockable>("Usages")!;
        dock.Factory.MoveDockable((IDock)usages.Owner!, dock.Find<IDock>("RightDock")!, usages, null);
        dock.Factory.HideDockable(usages);
        Assert.Equal(0, Count(dock, "Usages"));
        dock.ShowPanel("Usages");
        Expect(dock, "Usages");
        Assert.Equal("RightDock", dock.Find<IDockable>("Usages")!.Owner!.Id);
    });

    [Fact]
    public Task AFloatingPanelIsReusedAndItsWindowRestored() => Run(dock =>
    {
        dock.Factory.FloatDockable(dock.Find<IDockable>("Usages")!);
        Dispatcher.UIThread.RunJobs();
        var host = Assert.Single(dock.Layout.Windows!).Host!;
        host.SetWindowState(DockWindowState.Minimized);
        dock.ShowPanel("Usages");
        Assert.Equal(1, Count(dock, "Usages"));
        Assert.Single(dock.Layout.Windows!);
        Assert.NotEqual(DockWindowState.Minimized, host.GetWindowState());
    });

    [Fact]
    public Task AFoldedDockOpensWhenAPanelInsideIsShown() => Run(dock =>
    {
        dock.ToggleDock("bottom");
        Assert.True(dock.IsFolded("bottom"));
        dock.ShowPanel("Usages");
        Assert.False(dock.IsFolded("bottom"));
        Expect(dock, "Usages");
    });

    [Fact]
    public Task AnUnselectedTabInItsGroupBecomesTheFrontOne() => Run(dock =>
    {
        dock.ShowPanel("Output");
        dock.ShowPanel("Usages");
        Assert.Same(dock.Find<IDockable>("Usages"), ((IDock)dock.Find<IDockable>("Usages")!.Owner!).ActiveDockable);
        dock.ShowPanel("Git");
        dock.ShowPanel("Usages");
        Expect(dock, "Usages");
    });

    [Fact]
    public Task ADuplicatedPanelIdInASavedLayoutIsLoadedOnce() => Run(dock =>
    {
        var bottom = dock.Find<IDock>("BottomDock")!;
        var copy = new Dock.Model.Avalonia.Controls.Tool { Id = "Usages", Title = "Usages" };
        dock.Factory.AddDockable(bottom, copy);
        Assert.Equal(2, Count(dock, "Usages"));
        var later = new StudioDock();
        later.Restore(dock.Save());
        Assert.Equal(1, Count(later, "Usages"));
        dock.ShowPanel("Usages");
    });

    [Fact]
    public Task AnEditorTabOpenedAgainAfterItsDocumentFloatedIsNotDuplicated() => Run(dock =>
    {
        var id = dock.OpenTab("resource", "sprites:a", false)!.Id;
        dock.OpenTab("resource", "sprites:b", false);
        dock.Factory.FloatDockable(dock.DocumentOf(id)!);
        Dispatcher.UIThread.RunJobs();
        dock.OpenTab("resource", "sprites:a", true);
        Assert.Equal(1, dock.Documents().Count(d => d.Id == id));
        Assert.Equal(2, dock.Tabs.Tabs.Count);
    });
}
