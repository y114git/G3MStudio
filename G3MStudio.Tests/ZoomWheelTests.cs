using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using G3MStudio.Core.Workspace;
using G3MStudio.Editor;
using Window = Avalonia.Controls.Window;

#pragma warning disable CA2000 // windows made for a walk only

namespace G3MStudio.Tests;

public sealed class ZoomWheelTests
{
    private static void Pump(Window window)
    {
        for (var i = 0; i < 3; i++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Fact]
    public async Task CtrlWheelZoomsInAndOutInTheMiddleOfAScrolledHostAndTheWheelAloneScrolls()
    {
        await HeadlessApp.Run(() =>
        {
            var zoom = 5;
            var content = new Border { Width = 100 * zoom, Height = 100 * zoom };
            var host = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
            ZoomWheel.Attach(host, by =>
            {
                zoom = Math.Clamp(zoom + by, 1, 10);
                (content.Width, content.Height) = (100 * zoom, 100 * zoom);
                return true;
            });
            var window = new Window { Width = 200, Height = 200, Content = host };
            window.Show();
            try
            {
                Pump(window);
                host.Offset = new Vector(150, 150);
                Pump(window);
                var at = new Point(100, 100);

                window.MouseWheel(at, new Vector(0, 1), RawInputModifiers.Control);
                Pump(window);
                Assert.Equal(6, zoom);
                // The picture point under the pointer stays under it: (150+100)/500 of the content before and after.
                Assert.Equal(250.0 / 500 * 600 - 100, host.Offset.X, 1);

                window.MouseWheel(at, new Vector(0, -1), RawInputModifiers.Control);
                window.MouseWheel(at, new Vector(0, -1), RawInputModifiers.Control);
                Pump(window);
                Assert.Equal(4, zoom);

                var before = host.Offset;
                window.MouseWheel(at, new Vector(0, -1), RawInputModifiers.None);
                Pump(window);
                Assert.Equal(4, zoom);
                Assert.NotEqual(before.Y, host.Offset.Y);
            }
            finally { window.Close(); }

            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task CtrlWheelOnTheSpriteCanvasZoomsInBothDirectionsWhateverTheScrollPosition()
    {
        using var dir = new TempDir();
        string path;
        using (var data = TestData.Create(0))
        {
            TestData.AddPage(data);
            SpriteTemplate.Create(data, "spr_a");
            path = TestData.Write(dir.File("data.win"), data);
        }

        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            window.Show();
            try
            {
                await window.OpenAsync(path);
                window.Docking.OpenTab("resource", "sprites:spr_a", false);
                Dispatcher.UIThread.RunJobs();
                var sprite = window.GetVisualDescendants().OfType<SpriteEditorView>().Single();
                sprite.Tools.Canvas.Zoom = 8;
                Pump(window);
                var host = sprite.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "SpriteCanvasHost");
                var middle = host.TranslatePoint(new Point(host.Bounds.Width / 2, host.Bounds.Height / 2), window)!.Value;
                window.MouseWheel(middle, new Vector(0, -1), RawInputModifiers.Control);
                Pump(window);
                Assert.Equal(7, sprite.Tools.Canvas.Zoom);
                window.MouseWheel(middle, new Vector(0, 1), RawInputModifiers.Control);
                Pump(window);
                Assert.Equal(8, sprite.Tools.Canvas.Zoom);
            }
            finally { window.Close(); }
        });
    }
}
