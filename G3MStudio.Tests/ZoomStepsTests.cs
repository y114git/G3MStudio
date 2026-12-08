using Avalonia.Controls;
using Avalonia.VisualTree;
using G3MStudio.Editor;
using G3MStudio.Rooms;

namespace G3MStudio.Tests;

public sealed class ZoomStepsTests
{
    [Fact]
    public void StepsWalkDownBelowWholeSizeAndStopAtTheEnds()
    {
        var levels = ZoomSteps.Levels(1, 2, 4);
        Assert.Equal(0.75, ZoomSteps.Step(levels, 1, -1));
        Assert.Equal(0.5, ZoomSteps.Step(levels, 0.75, -1));
        Assert.Equal(ZoomSteps.Floor, ZoomSteps.Step(levels, 0.25, -1));
        Assert.Equal(ZoomSteps.Floor, ZoomSteps.Step(levels, ZoomSteps.Floor, -1));
        Assert.Equal(4, ZoomSteps.Step(levels, 4, 1));
        Assert.Equal(1, ZoomSteps.Step(levels, 0.75, 1));
        Assert.Equal(0.5, ZoomSteps.Step(levels, 0.6, -1)); // a zoom between steps goes to the next one in the direction
        Assert.Equal("0.25x", ZoomSteps.Label(0.25));
        Assert.Equal("3x", ZoomSteps.Label(3));
    }

    [Fact]
    public async Task TheSpriteEditorButtonsAndWheelStepBelowWholeSize()
    {
        var (workspace, sprite, dir) = await AutoRefreshTests.OpenAsync();
        using (dir)
        using (workspace)
        {
            await HeadlessApp.Run(async () =>
            {
                using var textures = new TextureBitmaps();
                var tab = new SpriteEditorView(sprite, textures, workspace);
                var window = new Window { Content = tab, Width = 1100, Height = 900 };
                window.Show();
                try
                {
                    await tab.Tools.Ready;
                    await AutoRefreshTests.Settle();
                    var canvas = tab.Tools.Canvas;
                    canvas.Zoom = 1;
                    var zoomOut = tab.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SpriteZoomOut");
                    zoomOut.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(0.75, canvas.Zoom);
                    zoomOut.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(0.5, canvas.Zoom);
                    Assert.Equal(sprite.Width * 0.5 + 1 + 2 * SpriteCanvas.Pad, canvas.Width, 3);
                    canvas.Zoom = 0.01;
                    Assert.Equal(ZoomSteps.Floor, canvas.Zoom);
                }
                finally { window.Close(); }
            });
        }
    }
}
