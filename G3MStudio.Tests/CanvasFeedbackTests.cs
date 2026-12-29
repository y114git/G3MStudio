using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using G3MLib.DataFile.Models;
using G3MStudio.Core.Workspace;
using G3MStudio.Editor;
using G3MStudio.Rooms;

namespace G3MStudio.Tests;

public sealed class CanvasFeedbackTests
{
    private static int Pixel(Window window, Point point)
    {
        Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame()!;
        using var data = frame.Lock();
        return Marshal.ReadInt32(data.Address, (int)point.Y * data.RowBytes + (int)point.X * 4);
    }

    [Fact]
    public Task SpriteHandlesFollowTheEdgeBeyondTheOldCanvas() => HeadlessApp.Run(() =>
    {
        using var sprite = new GameMakerSprite { Width = 30, Height = 16, MarginRight = 29, MarginBottom = 15 };
        using var textures = new TextureBitmaps();
        var canvas = new SpriteCanvas(sprite, textures) { CanResize = true, Zoom = 8 };
        var window = new Window { Width = 600, Height = 300, Content = new ScrollViewer { Content = canvas } };
        window.Show();
        try
        {
            var start = new Point(SpriteCanvas.Pad + 240 + 11, SpriteCanvas.Pad + 64);
            var end = start + new Vector(72, 0);
            var handle = Pixel(window, start);
            Assert.NotEqual(handle, Pixel(window, end));
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            Assert.Equal(39, canvas.ResizeDrag?.Width);
            Assert.Equal(handle, Pixel(window, end));
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.Equal(handle, Pixel(window, start));
        }
        finally { window.Close(); }
    });

    [Fact]
    public async Task AFrameLargerThanTheSpriteHasReachableHandlesAndFollowsUndo()
    {
        var (workspace, sprite, dir) = await AutoRefreshTests.OpenAsync();
        using var folder = dir;
        using var opened = workspace;
        workspace.Edit(new FrameListCommand("spr_auto", FrameListCommand.Duplicate, 0));
        await HeadlessApp.Run(async () =>
        {
            using var textures = new TextureBitmaps();
            using var session = new WorkspaceImageSession(workspace, "spr_auto");
            var canvas = new SpriteCanvas(sprite, textures);
            await canvas.ShowFrameAsync(0);
            session.CommitResize(0, new ResizeSpec(false, 48, 40), false, null);
            canvas.Refresh();
            await canvas.Ready;
            Assert.Equal((48, 40), canvas.PictureSize);
            Assert.Equal((1, 0), canvas.HandleAt(new Point(SpriteCanvas.Pad + 48 * canvas.Zoom + 11, SpriteCanvas.Pad + 20 * canvas.Zoom)));
            await canvas.ShowFrameAsync(1);
            Assert.Equal((32, 32), canvas.PictureSize);
            workspace.Undo();
            await canvas.ShowFrameAsync(0);
            Assert.Equal((32, 32), canvas.PictureSize);
            workspace.Redo();
            canvas.Refresh();
            await canvas.Ready;
            Assert.Equal((48, 40), canvas.PictureSize);
        });
    }

    [Fact]
    public async Task EscapeRestoresThePreviousTextureArea()
    {
        var (workspace, sprite, dir) = await AutoRefreshTests.OpenAsync();
        using var folder = dir;
        using var opened = workspace;
        await HeadlessApp.Run(async () =>
        {
            using var textures = new TextureBitmaps();
            var item = sprite.Textures[0].Texture!;
            var preview = new TexturePagePreview(item.TexturePage!, textures, items: [item]);
            var window = new Window { Width = 600, Height = 400, Content = preview };
            window.Show();
            try
            {
                await preview.Ready;
                preview.SetArea((1, 1, 3, 3));
                Dispatcher.UIThread.RunJobs();
                var image = preview.GetVisualDescendants().OfType<Image>().Single(i => i.Name == "PageImage");
                var start = image.TranslatePoint(new Point(5, 12), window)!.Value;
                var end = start + new Vector(12, 10);
                window.MouseDown(start, MouseButton.Left, RawInputModifiers.Shift);
                window.MouseMove(end, RawInputModifiers.LeftMouseButton | RawInputModifiers.Shift);
                Assert.NotEqual((1, 1, 3, 3), preview.Area);
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                window.MouseUp(end, MouseButton.Left);
                Assert.Equal((1, 1, 3, 3), preview.Area);

                // What a drag puts back must fit a page that was resized meanwhile.
                preview.SetArea((1, 1, preview.PictureSize!.Value.Width, 3));
                Assert.Null(preview.Area);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public Task OnePixelHandlesChooseTheNearestSideWithEveryModifierCombination() => HeadlessApp.Run(() =>
    {
        using var canvas = new ImageCanvas(new ImageState(new PixelBuffer(1, 1)));
        var window = new Window { Width = 300, Height = 300, Content = canvas };
        window.Show();
        try
        {
            canvas.ActualSize();
            var start = canvas.Origin + new Vector(5, 0.5);
            var end = start + new Vector(4, 0);
            Assert.Equal((1, 0), canvas.HandleAt(start));
            for (var i = 0; i < 8; i++)
            {
                var keys = ((i & 1) != 0 ? RawInputModifiers.Shift : 0)
                    | ((i & 2) != 0 ? RawInputModifiers.Control : 0)
                    | ((i & 4) != 0 ? RawInputModifiers.Alt : 0);
                window.MouseDown(start, MouseButton.Left, keys);
                window.MouseMove(end, RawInputModifiers.LeftMouseButton | keys);
                var drag = Assert.IsType<ResizeSpec>(canvas.ResizeDrag);
                Assert.Equal(5, drag.Width);
                Assert.Equal((i & 1) != 0 ? 5 : 1, drag.Height);
                Assert.Equal((i & 2) != 0, drag.Scale);
                Assert.Equal((i & 4) != 0, drag.AllFrames);
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                window.MouseUp(end, MouseButton.Left);
                Assert.Null(canvas.ResizeDrag);
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task ShiftKeepsAnAxisAlignedRectangleSquare() => HeadlessApp.Run(() =>
    {
        using var canvas = new ImageCanvas(new ImageState(new PixelBuffer(16, 16))) { Tool = ImageTool.Rectangle };
        var window = new Window { Width = 500, Height = 500, Content = canvas };
        window.Show();
        try
        {
            canvas.ZoomTo(8);
            var at = new Point(canvas.Origin.X + 20, canvas.Origin.Y + 20);
            window.MouseDown(at, MouseButton.Left, RawInputModifiers.Shift);
            window.MouseMove(at + new Vector(32, 0), RawInputModifiers.Shift | RawInputModifiers.LeftMouseButton);
            window.MouseUp(at + new Vector(32, 0), MouseButton.Left, RawInputModifiers.Shift);
            Assert.Equal(canvas.Primary, canvas.Picture.Get(6, 6));
        }
        finally { window.Close(); }
    });

    [Fact]
    public async Task SequencePointAndLinesFollowThePointerUntilEscape()
    {
        var (workspace, _, dir) = await AutoRefreshTests.OpenAsync();
        using var folder = dir;
        using var opened = workspace;
        await HeadlessApp.Run(() =>
        {
            var keys = new G3MLib.DataFile.GameMakerSimpleList<GameMakerSequence.Keyframe<GameMakerSequence.RealData>>();
            for (var key = 0; key <= 10; key += 10)
            {
                var frame = new GameMakerSequence.Keyframe<GameMakerSequence.RealData> { Key = key, Length = 1 };
                frame.Channels.Add(new GameMakerSequence.Keyframe<GameMakerSequence.RealData>.KeyframeChannel { Value = new GameMakerSequence.RealData { Value = key } });
                keys.Add(frame);
            }

            var track = new GameMakerSequence.Track { Name = new GameMakerString("position"), ModelName = new GameMakerString("GMRealTrack"), Tracks = [], Keyframes = new GameMakerSequence.RealKeyframes { List = keys } };
            var sequence = new GameMakerSequence { Name = new GameMakerString("seq_g"), Moments = [], BroadcastMessages = [], Tracks = [track] };
            workspace.Data.Sequences.Add(sequence);
            var graph = new SequenceGraphView(sequence, workspace);
            var window = new Window { Width = 600, Height = 400, Content = graph };
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                var start = graph.Surface.TranslatePoint(new Point(36, 204), window)!.Value;
                var end = start + new Vector(0, -84);
                var before = Pixel(window, end);
                window.MouseDown(start, MouseButton.Left);
                window.MouseMove(end, RawInputModifiers.LeftMouseButton);
                Assert.NotEqual(before, Pixel(window, end));
                Assert.Equal(0, graph.CurrentPoints[0].Value);
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                window.MouseUp(end, MouseButton.Left);
                Assert.Equal(before, Pixel(window, end));
                Assert.Equal(0, graph.CurrentPoints[0].Value);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public Task BlackAndWhitePixelsStandOutFromBothTransparencySquares() => HeadlessApp.Run(() =>
    {
        var picture = new PixelBuffer(8, 8);
        picture.Set(1, 1, new Rgba(0, 0, 0, 255));
        picture.Set(2, 1, new Rgba(255, 255, 255, 255));
        using var canvas = new ImageCanvas(new ImageState(picture));
        var window = new Window { Content = canvas, Width = 320, Height = 320 };
        window.Show();
        try
        {
            canvas.ZoomTo(16);
            int Shade(int x) => Pixel(window, canvas.Origin + new Vector(x * 16 + 8, 24)) & 255;
            Assert.Equal(0, Shade(1));
            Assert.Equal(255, Shade(2));
            Assert.InRange(Shade(3), 90, 180);
            Assert.InRange(Shade(4), 90, 180);
            Assert.NotEqual(Shade(3), Shade(4));
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task ARightButtonLinePreviewsTheSecondaryBrushAndItsMirror() => HeadlessApp.Run(() =>
    {
        using var canvas = new ImageCanvas(new ImageState(new PixelBuffer(16, 16)))
        {
            Tool = ImageTool.Line,
            ShowGrid = false,
            BrushSize = 3,
            Symmetry = SymmetryMode.Horizontal,
            Secondary = new Rgba(255, 0, 0, 255),
        };
        var window = new Window { Width = 400, Height = 400, Content = canvas };
        window.Show();
        try
        {
            canvas.ZoomTo(8);
            var start = canvas.Origin + new Vector(20, 20);
            var end = start + new Vector(16, 24);
            var mirror = canvas.Origin + new Vector(92, 44);
            window.MouseDown(start, MouseButton.Right);
            window.MouseMove(end, RawInputModifiers.RightMouseButton);
            var preview = Pixel(window, mirror);
            window.MouseUp(end, MouseButton.Right);
            Assert.Equal(canvas.Secondary, canvas.Picture.Get(11, 5));
            Assert.Equal(Pixel(window, mirror), preview);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task ASelectionMoveShowsTheSelectedPixelsBeforeRelease() => HeadlessApp.Run(() =>
    {
        var picture = new PixelBuffer(16, 8);
        picture.Set(2, 2, new Rgba(255, 0, 0, 255));
        using var canvas = new ImageCanvas(new ImageState(picture)) { ShowGrid = false, Tool = ImageTool.Move };
        canvas.SetSelection(PixelSelection.Rectangle(16, 8, 1, 1, 3, 3));
        var window = new Window { Width = 600, Height = 300, Content = canvas };
        window.Show();
        try
        {
            canvas.ZoomTo(8);
            var start = canvas.Origin + new Vector(20, 20);
            var end = start + new Vector(48, 0);
            var red = Pixel(window, start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            Assert.Equal(red, Pixel(window, end));
            Assert.Equal(Rgba.Clear, picture.Get(8, 2));
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.NotEqual(red, Pixel(window, end));
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task StretchShowsTheNewPixelsBeforeRelease() => HeadlessApp.Run(() =>
    {
        var picture = new PixelBuffer(16, 8);
        for (var y = 0; y < 8; y++)
            for (var x = 0; x < 16; x++) picture.Set(x, y, new Rgba(255, 0, 0, 255));
        using var canvas = new ImageCanvas(new ImageState(picture)) { ShowGrid = false };
        var window = new Window { Width = 600, Height = 300, Content = canvas };
        window.Show();
        try
        {
            canvas.ZoomTo(8);
            var start = new Point(canvas.Origin.X + 132, canvas.Origin.Y + 32);
            var sample = start + new Vector(28, 0);
            var red = Pixel(window, start - new Vector(28, 0));
            window.MouseDown(start, MouseButton.Left, RawInputModifiers.Control);
            window.MouseMove(start + new Vector(64, 0), RawInputModifiers.LeftMouseButton | RawInputModifiers.Control);
            Assert.True(canvas.ResizeDrag?.Scale);
            Assert.Equal(red, Pixel(window, sample));
            Assert.Equal(16, picture.Width);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task EscapeDropsAGuideDraggedFromARuler() => HeadlessApp.Run(() =>
    {
        var view = new RoomView();
        var ruler = new RoomRuler(view, Avalonia.Layout.Orientation.Horizontal) { Height = RoomRuler.Thickness, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
        var window = new Window { Width = 300, Height = 300, Content = new Panel { Children = { view, ruler } } };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var start = new Point(100, 5);
            var end = new Point(100, 150);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.MouseUp(end, MouseButton.Left);
            Assert.Empty(view.HorizontalGuides);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left);
            Assert.Single(view.HorizontalGuides);
        }
        finally { window.Close(); }
    });

    [Fact]
    public async Task EscapeDropsAFrameDraggedInTheStrip()
    {
        var (workspace, sprite, dir) = await AutoRefreshTests.OpenAsync();
        using var folder = dir;
        using var opened = workspace;
        workspace.Edit(new FrameListCommand("spr_auto", FrameListCommand.Duplicate, 0));
        await HeadlessApp.Run(async () =>
        {
            using var textures = new TextureBitmaps();
            var view = new SpriteFramesView(sprite, textures, workspace.History, workspace);
            var window = new Window { Width = 600, Height = 400, Content = view };
            window.Show();
            try
            {
                await view.Ready;
                window.UpdateLayout();
                var strip = view.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "SpriteStrip");
                var first = sprite.Textures[0];
                var start = strip.Children[0].TranslatePoint(new Point(10, 10), window)!.Value;
                var end = strip.Children[1].TranslatePoint(new Point(strip.Children[1].Bounds.Width + 4, 10), window)!.Value;
                window.MouseDown(start, MouseButton.Left);
                window.MouseMove(end, RawInputModifiers.LeftMouseButton);
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                window.MouseUp(end, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                Assert.Same(first, sprite.Textures[0]);
            }
            finally { window.Close(); }
        });
    }
}
