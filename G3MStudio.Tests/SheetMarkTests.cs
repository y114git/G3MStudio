using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using G3MStudio.Editor;
using G3MStudio.Rooms;

namespace G3MStudio.Tests;

public sealed class SheetMarkTests
{
    [Fact]
    public async Task EscapeCancelsAMovedGlyphBeforeTheButtonIsReleased()
    {
        var (workspace, sprite, dir) = await AutoRefreshTests.OpenAsync();
        using var folder = dir;
        using var opened = workspace;
        await HeadlessApp.Run(async () =>
        {
            using var textures = new TextureBitmaps();
            var sheet = new TextureItemView(sprite.Textures[0].Texture, textures) { MarkEditable = true };
            var window = new Window { Content = sheet, Width = 500, Height = 400 };
            window.Show();
            try
            {
                await sheet.Ready;
                sheet.Highlight((1, 1, 10, 10));
                window.UpdateLayout();
                var seen = new List<(int X, int Y, int W, int H)>();
                sheet.MarkEdited += seen.Add;
                var picture = sheet.GetVisualDescendants().OfType<Image>().Single(i => i.Source == sheet.Picture);
                var start = picture.TranslatePoint(new Point(3 * sheet.Zoom, 3 * sheet.Zoom), window)!.Value;
                var end = start + new Vector(3 * sheet.Zoom, 0);
                window.MouseDown(start, MouseButton.Left);
                window.MouseMove(end, RawInputModifiers.LeftMouseButton);
                window.MouseUp(end, MouseButton.Left);
                Assert.Equal((4, 1, 10, 10), Assert.Single(seen)); // the same drag does move when nothing cancels it
                seen.Clear();
                window.MouseDown(end, MouseButton.Left);
                window.MouseMove(end + (end - start), RawInputModifiers.LeftMouseButton);
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                window.MouseUp(end + (end - start), MouseButton.Left);
                Assert.Empty(seen);
                Assert.True(sheet.NudgeMark(Key.Right, false));
                Assert.Equal((5, 1, 10, 10), Assert.Single(seen));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task ArrowKeysMoveTheOutlineAndShiftResizesItWithOneReportPerKey()
    {
        await HeadlessApp.Run(() =>
        {
            using var textures = new TextureBitmaps();
            var sheet = new TextureItemView(null, textures) { MarkEditable = true };
            var seen = new List<(int X, int Y, int W, int H)>();
            sheet.MarkEdited += seen.Add;
            Assert.False(sheet.NudgeMark(Key.Right, false)); // nothing outlined yet
            sheet.Highlight((5, 5, 10, 10));
            Assert.True(sheet.NudgeMark(Key.Right, false));
            Assert.True(sheet.NudgeMark(Key.Down, true));
            Assert.False(sheet.NudgeMark(Key.A, false));
            Assert.Equal([(6, 5, 10, 10), (6, 5, 10, 11)], seen);
            sheet.MarkEditable = false;
            Assert.False(sheet.NudgeMark(Key.Left, false));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void MarkStaysInsideTheUshortRange()
    {
        Assert.Equal((0, 0, 1, 65535), TextureItemView.ClampMark((-3, -1, 0, 70000)));
        Assert.Equal((65535, 7, 5, 9), TextureItemView.ClampMark((65536, 7, 5, 9)));
    }
}
