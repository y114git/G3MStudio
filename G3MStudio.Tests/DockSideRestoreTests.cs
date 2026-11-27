using Avalonia.Controls;
using Avalonia.Threading;
using Dock.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using G3MStudio.Docking;

namespace G3MStudio.Tests;

public sealed class DockSideRestoreTests
{
    private static Task Run(Action<StudioDock> test) => HeadlessApp.Run(() =>
    {
        var dock = new StudioDock();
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

    private static string[] PanelsOf(string side) => side switch { "left" => ["Explorer", "Search"], "right" => ["Inspector"], _ => ["History", "Git", "Problems", "Output", "Usages", "Reference"] };

    private static string IdOf(string side) => side switch { "left" => "LeftDock", "right" => "RightDock", _ => "BottomDock" };

    private static IEnumerable<IDockable> Flatten(IDockable d) => d is IDock dk ? new[] { d }.Concat((dk.VisibleDockables ?? []).SelectMany(Flatten)) : [d];

    private static void FloatSide(StudioDock dock, string side)
    {
        foreach (var id in PanelsOf(side)) dock.Factory.FloatDockable(dock.Find<IDockable>(id)!);
        Dispatcher.UIThread.RunJobs();
    }

    // Folds and opens the side through the entry the chevron buttons use, and checks the one docked dock it acts on.
    private static void AssertFolds(StudioDock dock, string side)
    {
        Assert.False(dock.IsFolded(side));
        var docked = Assert.Single(Flatten(dock.Layout).OfType<IToolDock>(), d => d.Id == IdOf(side));
        dock.ToggleDock(side);
        Dispatcher.UIThread.RunJobs();
        Assert.True(dock.IsFolded(side));
        Assert.Equal(0, docked.Proportion);
        dock.ToggleDock(side);
        Dispatcher.UIThread.RunJobs();
        Assert.False(dock.IsFolded(side));
        Assert.InRange(docked.Proportion, 0.05, 0.6);
    }

    [Theory]
    [InlineData("left")]
    [InlineData("right")]
    [InlineData("bottom")]
    public Task PanelsDockedBackOneByOneLeaveAWorkingFoldButton(string side) => Run(dock =>
    {
        FloatSide(dock, side);
        Assert.True(dock.IsFolded(side));
        foreach (var id in PanelsOf(side)) dock.DockHome(dock.Find<IDockable>(id)!);
        Dispatcher.UIThread.RunJobs();
        AssertFolds(dock, side);
    });

    [Theory]
    [InlineData("left", DockOperation.Left)]
    [InlineData("right", DockOperation.Right)]
    [InlineData("bottom", DockOperation.Bottom)]
    public Task PanelsDroppedOnTheWindowEdgeNeverMakeTheFoldButtonActOnAFloatingCopy(string side, DockOperation edge) => Run(dock =>
    {
        FloatSide(dock, side);
        var main = dock.Find<IDock>("Main")!;
        dock.Factory.SplitToDock(main, dock.Find<IDockable>(PanelsOf(side)[0])!, edge);
        Dispatcher.UIThread.RunJobs();
        var before = dock.Layout.Windows!.SelectMany(w => Flatten(w.Layout!)).OfType<IToolDock>().Select(d => d.Proportion).ToList();
        dock.ToggleDock(side);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(before, dock.Layout.Windows!.SelectMany(w => Flatten(w.Layout!)).OfType<IToolDock>().Select(d => d.Proportion));
    });

    [Theory]
    [InlineData("left", null)]
    [InlineData("right", "Dropped")]
    [InlineData("bottom", "")]
    public Task ADockMadeByADropWithAnotherIdIsFoundByItsAlignment(string side, string? id) => Run(dock =>
    {
        dock.Find<IToolDock>(IdOf(side))!.Id = id!;
        AssertFolds(dock, side);
    });

    [Fact]
    public Task ASideWhoseDockIsGoneCountsAsFoldedAndToggleAllStillOpensTheOthers() => Run(dock =>
    {
        FloatSide(dock, "left");
        Assert.True(dock.IsFolded("left"));
        dock.ToggleDock("left");
        dock.ToggleAll();
        Dispatcher.UIThread.RunJobs();
        Assert.True(dock.IsFolded("right") && dock.IsFolded("bottom"));
        dock.ToggleAll();
        Dispatcher.UIThread.RunJobs();
        Assert.False(dock.IsFolded("right"));
        Assert.False(dock.IsFolded("bottom"));
    });

    [Fact]
    public Task APanelDroppedIntoTheOppositeSideKeepsTheFoldButtonsApart() => Run(dock =>
    {
        dock.Factory.MoveDockable(dock.Find<IToolDock>("LeftDock")!, dock.Find<IToolDock>("RightDock")!, dock.Find<IDockable>("Explorer")!, null);
        Dispatcher.UIThread.RunJobs();
        dock.ToggleDock("right");
        Dispatcher.UIThread.RunJobs();
        Assert.True(dock.IsFolded("right"));
        Assert.False(dock.IsFolded("left"));
    });
}
