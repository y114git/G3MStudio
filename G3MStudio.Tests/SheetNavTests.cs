using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using G3MStudio.Editor;

namespace G3MStudio.Tests;

public sealed class SheetNavTests
{
    [Fact]
    public async Task ThePageZoomsWithCtrlWheelPansWithTheMiddleButtonPicksAreasAndOpensTheItemClicked()
    {
        var file = Corpus.Files(Corpus.Folder).First();
        using var dir = new TempDir();
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                await window.OpenAsync(file);
                var data = window.Workspaces.Current!.Data;
                var page = data.EmbeddedTextures.OrderByDescending(t => data.TexturePageItems.Count(i => ReferenceEquals(i.TexturePage, t))).First();
                window.Docking.OpenTab("resource", "embeddedTextures:" + page.Name!.Content, false);
                for (var i = 0; i < 20; i++)
                {
                    await Task.Delay(50);
                    Dispatcher.UIThread.RunJobs();
                }

                var preview = window.GetVisualDescendants().OfType<TexturePagePreview>().Single();
                await preview.Ready;
                var scroll = preview.GetVisualDescendants().OfType<ScrollViewer>().First();
                var image = preview.GetVisualDescendants().OfType<Image>().First(i => i.Name == "PageImage");
                var hover = preview.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Rectangle>().First(r => r.Name == "PageHover");
                var item = data.TexturePageItems.First(i => ReferenceEquals(i.TexturePage, page) && i.SourceWidth > 20 && i.SourceHeight > 20);

                // Ctrl+wheel zooms in steps and never scrolls.
                var inside = new Point(800, 300);
                window.MouseWheel(inside, new Vector(0, 1), RawInputModifiers.Control);
                Assert.Equal(2, preview.Zoom);
                window.MouseWheel(inside, new Vector(0, -1), RawInputModifiers.Control);
                window.MouseWheel(inside, new Vector(0, -1), RawInputModifiers.Control);
                Assert.Equal(0.75, preview.Zoom);
                window.MouseWheel(inside, new Vector(0, 2), RawInputModifiers.Control);
                Assert.Equal(2, preview.Zoom);
                Dispatcher.UIThread.RunJobs();

                // The outline of the hovered item hugs it exactly: one line outside each edge, at the zoom in use.
                scroll.Offset = new Vector(item.SourceX * 2, item.SourceY * 2);
                Dispatcher.UIThread.RunJobs();
                var origin = image.TranslatePoint(new Point(0, 0), window)!.Value;
                var centre = new Point(origin.X + (item.SourceX + item.SourceWidth / 2.0) * 2, origin.Y + (item.SourceY + item.SourceHeight / 2.0) * 2);
                window.MouseMove(centre);
                Dispatcher.UIThread.RunJobs();
                Assert.True(hover.IsVisible);
                var line = hover.StrokeThickness;
                Assert.Equal((item.SourceX * 2 - line, item.SourceY * 2 - line, item.SourceWidth * 2 + 2 * line, item.SourceHeight * 2 + 2 * line), (hover.Margin.Left, hover.Margin.Top, hover.Width, hover.Height));

                // While the middle button is held the picture moves with the pointer and the outline stays hidden.
                var before = scroll.Offset;
                window.MouseDown(centre, MouseButton.Middle);
                window.MouseMove(centre + new Vector(-30, -20), RawInputModifiers.MiddleMouseButton);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(before + new Vector(30, 20), scroll.Offset);
                Assert.False(hover.IsVisible);
                // Another button let go meanwhile does not end the pan.
                window.MouseUp(centre + new Vector(-30, -20), MouseButton.Left, RawInputModifiers.MiddleMouseButton);
                window.MouseMove(centre + new Vector(-40, -20), RawInputModifiers.MiddleMouseButton);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(before + new Vector(40, 20), scroll.Offset);
                window.MouseUp(centre + new Vector(-30, -20), MouseButton.Middle);
                Dispatcher.UIThread.RunJobs();

                // Shift+drag picks an area in page pixels.
                origin = image.TranslatePoint(new Point(0, 0), window)!.Value;
                var from = centre + new Vector(1, 1);
                window.MouseMove(from);
                window.MouseDown(from, MouseButton.Left, RawInputModifiers.Shift);
                window.MouseMove(from + new Vector(10 * 2, 6 * 2), RawInputModifiers.Shift | RawInputModifiers.LeftMouseButton);
                window.MouseUp(from + new Vector(10 * 2, 6 * 2), MouseButton.Left, RawInputModifiers.Shift);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(((int)((from.X - origin.X) / 2), (int)((from.Y - origin.Y) / 2), 11, 7), preview.Area);
                preview.SetArea(null);
                Assert.Null(preview.Area);

                // A plain click on an item opens its tab.
                window.MouseMove(centre);
                window.MouseDown(centre, MouseButton.Left);
                window.MouseUp(centre, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                Assert.StartsWith("texturePageItems:", window.Docking.Tabs.Get(window.Docking.ActiveTabId!)?.Key, StringComparison.Ordinal);
            }
            finally
            {
                window.Close();
            }
        });
    }
}
