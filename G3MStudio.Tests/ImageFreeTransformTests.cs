using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using G3MStudio.Core.Workspace;
using G3MStudio.Editor;

namespace G3MStudio.Tests;

/// <summary>Free transform: the edit sizes, turns and moves the selected pixels in place, and the canvas box previews it, applies it with Enter and puts it back with Escape.</summary>
public sealed class ImageFreeTransformTests
{
    private static readonly Rgba Red = new(255, 0, 0, 255);

    [Fact]
    public void TheEditSizesTheSelectedPixelsAboutTheirCentreAndTheSelectionFollows()
    {
        var picture = new PixelBuffer(8, 8);
        for (var y = 2; y < 4; y++)
            for (var x = 2; x < 4; x++) picture.Set(x, y, Red);
        var state = new ImageState(picture, PixelSelection.Rectangle(8, 8, 2, 2, 3, 3));
        ImageOps.Run(state, ImageOps.FreeTransformOf(4, 4, 0, 1, 0, false));
        Assert.Equal(new Box(2, 1, 4, 4), state.Selection!.Bounds());
        Assert.Equal(Red, state.Picture.Get(2, 1));
        Assert.Equal(Red, state.Picture.Get(5, 4));
        Assert.Equal(default, state.Picture.Get(1, 1));

        // a quarter turn of a 4 x 2 strip stands it up on the same centre, and the op text replays to the same pixels
        var strip = new PixelBuffer(8, 8);
        for (var x = 2; x < 6; x++)
            for (var y = 3; y < 5; y++) strip.Set(x, y, Red);
        var turned = new ImageState(strip, PixelSelection.Rectangle(8, 8, 2, 3, 5, 4));
        ImageOps.Run(turned, ImageOp.Parse(ImageOps.FreeTransformOf(4, 2, 90, 0, 0, false).ToString()));
        Assert.Equal(new Box(3, 2, 2, 4), turned.Selection!.Bounds());
    }

    private static Point At(ImageCanvas canvas, Window window, double x, double y) => canvas.TranslatePoint(new Point(canvas.Origin.X + x * canvas.Zoom, canvas.Origin.Y + y * canvas.Zoom), window)!.Value;

    private static void Drag(Window window, Point from, Point to)
    {
        window.MouseMove(from);
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        window.MouseUp(to, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public async Task TheBoxPreviewsTheRealPixelsEscapePutsThemBackAndEnterAppliesOneUndoStep()
    {
        await HeadlessApp.Run(async () =>
        {
            var picture = new PixelBuffer(16, 8);
            picture.Set(0, 0, Red);
            using var view = new ImageEditorView(new LocalImageSession(picture));
            var window = new Window { Width = 1100, Height = 700, Content = view };
            window.Show();
            try
            {
                await LayoutAudit.Settle();
                var canvas = view.Canvas;
                Assert.True(view.Run("img.freeTransform"));
                Assert.True(canvas.Transforming);

                Drag(window, At(canvas, window, 4.5, 4.5), At(canvas, window, 7.5, 4.5)); // inside: a move by 3
                Assert.Equal(Red, canvas.Picture.Get(3, 0));
                Assert.Equal(default, canvas.Picture.Get(0, 0));
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Dispatcher.UIThread.RunJobs();
                Assert.False(canvas.Transforming);
                Assert.Equal(Red, canvas.Picture.Get(0, 0));
                Assert.Equal(default, canvas.Picture.Get(3, 0));

                // the bottom right corner dragged to one and a half times the size: the top left corner stays, the canvas keeps its size
                view.Run("img.freeTransform");
                Drag(window, At(canvas, window, 16, 8), At(canvas, window, 24, 12));
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Dispatcher.UIThread.RunJobs();
                Assert.False(canvas.Transforming);
                Assert.Equal((16, 8), (canvas.Picture.Width, canvas.Picture.Height));
                Assert.Equal(Red, canvas.Picture.Get(1, 1));
                view.Undo();
                Assert.Equal(default, canvas.Picture.Get(1, 1));
                Assert.Equal(Red, canvas.Picture.Get(0, 0));

                // an odd change of width keeps the far side where it was
                view.Run("img.freeTransform");
                Drag(window, At(canvas, window, 16, 4), At(canvas, window, 19, 4));
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(Red, canvas.Picture.Get(0, 0));
                view.Undo();

                // undo while the box is on takes back the box, not the edit before it
                view.Run("img.freeTransform");
                Drag(window, At(canvas, window, 4.5, 4.5), At(canvas, window, 7.5, 4.5));
                view.Undo();
                Assert.False(canvas.Transforming);
                Assert.Equal(Red, canvas.Picture.Get(0, 0));
                Assert.Equal(default, canvas.Picture.Get(3, 0));
            }
            finally
            {
                window.Close();
            }
        });
    }
}
