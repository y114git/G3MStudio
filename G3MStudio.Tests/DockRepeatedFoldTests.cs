using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;
using Dock.Model.Controls;
using G3MStudio.Docking;
using G3MStudio.Theme;

namespace G3MStudio.Tests;

public sealed class DockRepeatedFoldTests
{
    private static readonly string[] Sides = ["left", "right", "bottom"];

    private static async Task Settle()
    {
        for (var i = 0; i < 60; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
    }

    private static double Width(Window window, string id) => window.GetVisualDescendants().OfType<ToolDockControl>().First(c => (c.DataContext as IToolDock)?.Id == id).Bounds.Width;

    private static double Height(Window window, string id) => window.GetVisualDescendants().OfType<ToolDockControl>().First(c => (c.DataContext as IToolDock)?.Id == id).Bounds.Height;

    private static double Extent(Window window, string side) => side == "bottom" ? Height(window, "BottomDock") : Width(window, side == "left" ? "LeftDock" : "RightDock");

    private static async Task Timed(bool animated, Func<StudioDock, Window, Task> body)
    {
        await HeadlessApp.Run(async () =>
        {
            Motion.TimedInHeadless = animated;
            var dock = new StudioDock(editor: tab => new TextBlock { Text = tab.Key });
            var control = new DockControl();
            dock.Attach(control);
            var window = new Window { Width = 1920, Height = 1080, Content = control };
            window.Show();
            try
            {
                Motion.SetLevel(animated ? "Full" : "Off");
                await Settle();
                await body(dock, window);
            }
            finally
            {
                window.Close();
                Motion.CancelAll();
                Dispatcher.UIThread.RunJobs();
                Motion.TimedInHeadless = false;
                Motion.SetLevel("Medium");
            }
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task FoldingAndOpeningTheSidesManyTimesNeverMakesThemSmaller(bool animated, bool quick) => Timed(animated, async (dock, window) =>
    {
        var (left, right, bottom) = (Width(window, "LeftDock"), Width(window, "RightDock"), Height(window, "BottomDock"));
        for (var round = 0; round < 8; round++)
        {
            foreach (var side in Sides)
            {
                dock.ToggleDock(side);
                if (!quick)
                {
                    await Settle();
                    Assert.True(Extent(window, side) < 2, $"{side} left {Extent(window, side)} px when folded in round {round}");
                    // The window saves its view a moment after every fold; that must leave the dock folded.
                    dock.Save();
                    await Settle();
                    Assert.True(Extent(window, side) < 2, $"{side} came back to {Extent(window, side)} px after the view was saved in round {round}");
                }

                dock.ToggleDock(side);
                await Settle();
            }

            dock.ToggleAll();
            await Settle();
            dock.ToggleAll();
            await Settle();
            Assert.Equal(left, Width(window, "LeftDock"), 1);
            Assert.Equal(right, Width(window, "RightDock"), 1);
            Assert.Equal(bottom, Height(window, "BottomDock"), 1);
        }
    });
}
