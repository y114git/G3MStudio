using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using G3MStudio.Core.Workspace;
using G3MStudio.Editor;

namespace G3MStudio.Tests;

public sealed class TouchNavTests
{
    [Fact]
    public async Task TwoFingersZoomAndPanTheCanvasAndTheFirstFingerDrawsNothing()
    {
        await HeadlessApp.Run(() =>
        {
            var canvas = new ImageCanvas(new ImageState(new PixelBuffer(64, 64))) { Tool = ImageTool.Pencil, Primary = new Rgba(255, 0, 0, 255) };
            var window = new Window { Content = canvas, Width = 600, Height = 400 };
            window.Show();
            var edits = 0;
            canvas.Edited += _ => edits++;
            var zoom = canvas.Zoom;

            var first = window.TouchBegin(new Point(250, 200));
            var second = window.TouchBegin(new Point(350, 200));
            var middle = canvas.ToPicture(canvas.TranslatePoint(new Point(300, 200), window)!.Value);
            window.TouchMove(first, new Point(200, 200));
            window.TouchMove(second, new Point(400, 200));
            Assert.Equal(zoom * 2, canvas.Zoom, 3);
            Assert.Equal(middle, canvas.ToPicture(canvas.TranslatePoint(new Point(300, 200), window)!.Value));

            var origin = canvas.Origin;
            window.TouchMove(first, new Point(220, 230));
            window.TouchMove(second, new Point(420, 230));
            Near(origin + new Vector(20, 30), canvas.Origin);

            // A third finger and a lift mid-gesture neither draw nor make the view jump.
            var third = window.TouchBegin(new Point(320, 300));
            window.TouchEnd(second, new Point(420, 230));
            var zoomed = canvas.Zoom;
            window.TouchMove(first, new Point(230, 230));
            window.TouchMove(third, new Point(330, 300));
            Assert.Equal(zoomed, canvas.Zoom, 3);
            Near(origin + new Vector(30, 30), canvas.Origin);
            window.TouchEnd(third, new Point(330, 300));
            window.TouchEnd(first, new Point(230, 230));
            Assert.Equal(0, edits);
            Assert.All(Enumerable.Range(0, 64 * 64), i => Assert.Equal(0, canvas.Picture.Get(i % 64, i / 64).A));
        });
    }

    [Fact]
    public async Task TwoAndThreeFingerTapsAreReportedAndAPinchIsNot()
    {
        await HeadlessApp.Run(() =>
        {
            var canvas = new ImageCanvas(new ImageState(new PixelBuffer(64, 64))) { Tool = ImageTool.Pencil };
            var window = new Window { Content = canvas, Width = 600, Height = 400 };
            window.Show();
            var taps = new List<int>();
            canvas.TouchTapped += taps.Add;

            void Tap(params Point[] at)
            {
                var fingers = at.Select(p => window.TouchBegin(p)).ToList();
                for (var i = 0; i < fingers.Count; i++) window.TouchEnd(fingers[i], at[i]);
            }

            Tap(new Point(250, 200), new Point(350, 200));
            Tap(new Point(250, 200), new Point(300, 200), new Point(350, 200));
            var a = window.TouchBegin(new Point(250, 200));
            var b = window.TouchBegin(new Point(350, 200));
            window.TouchMove(b, new Point(400, 200));
            window.TouchEnd(a, new Point(250, 200));
            window.TouchEnd(b, new Point(400, 200));
            // A first finger that moved (a stroke) before the second landed is no tap.
            var c = window.TouchBegin(new Point(250, 200));
            window.TouchMove(c, new Point(280, 200));
            var d = window.TouchBegin(new Point(350, 200));
            window.TouchEnd(c, new Point(280, 200));
            window.TouchEnd(d, new Point(350, 200));
            Assert.Equal([2, 3], taps);
        });
    }

    [Fact]
    public async Task AFingerLiftedOutsideTheCanvasEndsThePinch()
    {
        await HeadlessApp.Run(() =>
        {
            var canvas = new ImageCanvas(new ImageState(new PixelBuffer(64, 64))) { Tool = ImageTool.Pencil, Primary = new Rgba(255, 0, 0, 255), Width = 300 };
            var window = new Window { Content = new DockPanel { Children = { canvas, new Border() } }, Width = 600, Height = 400 };
            DockPanel.SetDock(canvas, Avalonia.Controls.Dock.Left);
            window.Show();
            var edits = 0;
            canvas.Edited += _ => edits++;

            var a = window.TouchBegin(new Point(100, 200));
            var b = window.TouchBegin(new Point(200, 200));
            window.TouchMove(b, new Point(500, 200));
            window.TouchEnd(b, new Point(500, 200));
            window.TouchEnd(a, new Point(100, 200));

            var at = new Point(150, 200); // the middle of the canvas, which the pinch zoomed
            window.TouchEnd(window.TouchBegin(at), at);
            Assert.Equal(1, edits); // the gesture is over: one finger draws again
        });
    }

    [Fact]
    public void APenStrokeReplaysAsOneOpPerRunOfOneSizeJoinedAtTheirEnds()
    {
        (int X, int Y)[] points = [(0, 0), (1, 0), (2, 0), (3, 0), (4, 0)];
        var runs = ImageCanvas.Runs(points, [3, 3, 1, 1, 2]).Select(r => (string.Join(" ", r.Points), r.Size)).ToList();
        Assert.Equal([("(0, 0) (1, 0)", 3), ("(1, 0) (2, 0) (3, 0)", 1), ("(3, 0) (4, 0)", 2)], runs);
        Assert.Equal(points, Assert.Single(ImageCanvas.Runs(points, [2, 2, 2, 2, 2])).Points); // one size: one op, as before
    }

    private static void Near(Point expected, Point actual)
    {
        Assert.Equal(expected.X, actual.X, 6);
        Assert.Equal(expected.Y, actual.Y, 6);
    }

    [Fact]
    public async Task OneFingerStillDraws()
    {
        await HeadlessApp.Run(() =>
        {
            var canvas = new ImageCanvas(new ImageState(new PixelBuffer(64, 64))) { Tool = ImageTool.Pencil, Primary = new Rgba(255, 0, 0, 255) };
            var window = new Window { Content = canvas, Width = 600, Height = 400 };
            window.Show();
            var edits = 0;
            canvas.Edited += _ => edits++;
            var at = canvas.TranslatePoint(new Point(canvas.Origin.X + 10.5 * canvas.Zoom, canvas.Origin.Y + 10.5 * canvas.Zoom), window)!.Value;
            window.TouchEnd(window.TouchBegin(at), at);
            Assert.Equal(1, edits);
        });
    }
}
