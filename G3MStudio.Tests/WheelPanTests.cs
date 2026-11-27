using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using G3MStudio.Core.Workspace;
using G3MStudio.Editor;
using G3MStudio.Rooms;
using Window = Avalonia.Controls.Window;

#pragma warning disable CA2000 // windows made for a walk only

namespace G3MStudio.Tests;

/// <summary>A horizontal wheel or a touch pad swipe pans sideways in every view that pans itself, like the tab strips and scroll viewers do.</summary>
public sealed class WheelPanTests
{
    private static readonly Point Pointer = new(200, 150);

    [Fact]
    public async Task RoomViewPansSideways()
    {
        await HeadlessApp.Run(() =>
        {
            var view = new RoomView { Scene = new RoomScene { Width = 4000, Height = 4000, Items = [] }, Zoom = 2 };
            var window = new Window { Content = view, Width = 600, Height = 400 };
            window.Show();
            try
            {
                var start = view.Offset;
                var step = WheelPan.Step / 2;

                window.MouseWheel(Pointer, new Vector(1, 0));
                Assert.Equal(start.X - step, view.Offset.X, 6);
                Assert.Equal(start.Y, view.Offset.Y, 6);

                window.MouseWheel(Pointer, new Vector(0, 1));
                Assert.Equal(start.X - step, view.Offset.X, 6);
                Assert.Equal(start.Y - step, view.Offset.Y, 6);

                window.MouseWheel(Pointer, new Vector(-1, -1));
                Assert.Equal(start.X, view.Offset.X, 6);
                Assert.Equal(start.Y, view.Offset.Y, 6);

                window.MouseWheel(Pointer, new Vector(0, 1), RawInputModifiers.Shift);
                Assert.Equal(start.X - step, view.Offset.X, 6);
                window.MouseWheel(Pointer, new Vector(1, 0), RawInputModifiers.Shift);
                Assert.Equal(start.X - 2 * step, view.Offset.X, 6);
                Assert.Equal(start.Y, view.Offset.Y, 6);

                var zoom = view.Zoom;
                window.MouseWheel(Pointer, new Vector(0, 1), RawInputModifiers.Control);
                Assert.True(view.Zoom > zoom);
            }
            finally { window.Close(); }

            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ImageCanvasPansSideways()
    {
        await HeadlessApp.Run(() =>
        {
            var canvas = new ImageCanvas(new ImageState(new PixelBuffer(512, 512)));
            var window = new Window { Content = canvas, Width = 600, Height = 400 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            try
            {
                var start = canvas.Origin;
                window.MouseWheel(Pointer, new Vector(1, 0));
                Assert.Equal((start.X + WheelPan.Step, start.Y), (canvas.Origin.X, canvas.Origin.Y));
                window.MouseWheel(Pointer, new Vector(0, 1));
                Assert.Equal((start.X + WheelPan.Step, start.Y + WheelPan.Step), (canvas.Origin.X, canvas.Origin.Y));
                window.MouseWheel(Pointer, new Vector(-1, -1));
                Assert.Equal(start, canvas.Origin);
                window.MouseWheel(Pointer, new Vector(1, 0), RawInputModifiers.Shift);
                Assert.Equal((start.X + WheelPan.Step, start.Y), (canvas.Origin.X, canvas.Origin.Y));

                var (zoom, under) = (canvas.Zoom, canvas.ToPicture(Pointer));
                window.MouseWheel(Pointer, new Vector(0, 1), RawInputModifiers.Control);
                Assert.True(canvas.Zoom > zoom);
                Assert.Equal(under.X, canvas.ToPicture(Pointer).X, 6);
            }
            finally { window.Close(); }

            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task PathViewPansSidewaysAndStillZoomsWithThePlainWheel()
    {
        await HeadlessApp.Run(() =>
        {
            var view = new PathView(new G3MLib.DataFile.Models.GameMakerPath());
            var window = new Window { Content = view, Width = 600, Height = 400 };
            window.Show();
            var (pan, zoom) = (typeof(PathView).GetField("_pan", BindingFlags.NonPublic | BindingFlags.Instance)!, typeof(PathView).GetField("_zoom", BindingFlags.NonPublic | BindingFlags.Instance)!);
            try
            {
                Assert.Equal(new Vector(0, 0), (Vector)pan.GetValue(view)!);
                window.MouseWheel(Pointer, new Vector(1, 0));
                Assert.Equal(new Vector(WheelPan.Step, 0), (Vector)pan.GetValue(view)!);
                Assert.Equal(1.0, (double)zoom.GetValue(view)!);

                window.MouseWheel(Pointer, new Vector(0, 1), RawInputModifiers.Shift);
                Assert.Equal(new Vector(2 * WheelPan.Step, 0), (Vector)pan.GetValue(view)!);
                Assert.Equal(1.0, (double)zoom.GetValue(view)!);

                window.MouseWheel(Pointer, new Vector(0, 1));
                Assert.True((double)zoom.GetValue(view)! > 1);
            }
            finally { window.Close(); }

            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ScrollViewerWithZoomWheelStillScrollsSidewaysAndCtrlNeverScrolls()
    {
        await HeadlessApp.Run(() =>
        {
            var host = new ScrollViewer { Content = new Border { Width = 2000, Height = 2000 }, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            ZoomWheel.Attach(host, _ => true);
            var window = new Window { Content = host, Width = 400, Height = 300 };
            window.Show();
            try
            {
                window.UpdateLayout();
                window.MouseWheel(Pointer, new Vector(-1, 0));
                Assert.True(host.Offset.X > 0);
                Assert.Equal(0, host.Offset.Y);
                var at = host.Offset;
                window.MouseWheel(Pointer, new Vector(0, -1), RawInputModifiers.Shift);
                Assert.True(host.Offset.X > at.X);
                Assert.Equal(0, host.Offset.Y);
                at = host.Offset;
                window.MouseWheel(Pointer, new Vector(-1, -1), RawInputModifiers.Control);
                Assert.Equal(at, host.Offset);
            }
            finally { window.Close(); }

            return Task.CompletedTask;
        });
    }
}
