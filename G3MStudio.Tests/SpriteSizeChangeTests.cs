using Avalonia.Threading;
using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Workspace;
using ImageMagick;

namespace G3MStudio.Tests;

/// <summary>
/// New pictures of another size keep a sprite's collision and its place in the game: the box, its mode and the masks stay where they were on the art, the origin moves with
/// the art, the file saves and reads back, and one undo puts everything back. "Fit" gives the box the whole new picture instead.
/// </summary>
public sealed class SpriteSizeChangeTests
{
    private static readonly Rgba Red = new(255, 0, 0, 255), Blue = new(0, 0, 255, 255);

    private static PixelBuffer Solid(int width, int height, Rgba colour)
    {
        var picture = new PixelBuffer(width, height);
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++) picture.Set(x, y, colour);
        return picture;
    }

    // spr_p is a 16 x 16 player with a red 8 x 8 body at (4, 8), the origin at its feet (8, 16) and a manual precise box around the body.
    private static (GameMakerData Data, EditHistory History, GameMakerSprite Sprite) Player(bool modern, int frames = 1)
    {
        var data = TestData.Create(0);
        if (!modern) data.SetGMS2Version(2023, 6); // masks cover the whole picture before 2024.6, as in UNDERTALE
        TestData.AddPage(data);
        var history = new EditHistory(data);
        var art = new PixelBuffer(16, 16);
        for (var y = 8; y < 16; y++)
            for (var x = 4; x < 12; x++) art.Set(x, y, Red);
        history.Execute(ResourceTemplates.NewSprite(data, "spr_p", [.. Enumerable.Repeat(art, frames)]));
        history.Execute(new SpriteOriginCommand("spr_p", 8, 16));
        history.Execute(new SpriteMaskCommand("spr_p", MaskMode.Manual, MaskShape.Precise, new MaskBox(4, 8, 11, 15)));
        return (data, history, data.Sprites.ByName("spr_p"));
    }

    private static (int, int, int, int, uint, int, int) State(GameMakerSprite s) =>
        (s.MarginLeft, s.MarginTop, s.MarginRight, s.MarginBottom, s.BBoxMode, s.OriginX, s.OriginY);

    private static bool Solid(GameMakerSprite.MaskEntry mask, int x, int y) => (mask.Data[y * ((mask.Width + 7) / 8) + x / 8] & (0x80 >> (x % 8))) != 0;

    // The library refuses masks of the wrong size on save; what reads back is what was written.
    private static void AssertReadsBack(GameMakerData data)
    {
        if (!data.IsVersionAtLeast(2024, 6))
        {
            // a generated file set to an older version does not read back as a whole, so the sizes the writer checks are checked here
            var sprite = data.Sprites.ByName("spr_p");
            var (width, height) = sprite.CalculateMaskDimensions(data);
            Assert.All(sprite.CollisionMasks, m => Assert.Equal((width, height, (width + 7) / 8 * height), (m.Width, m.Height, m.Data.Length)));
            return;
        }

        using var back = GameMakerIO.Read(new MemoryStream(TestData.Bytes(data)));
        var (mine, read) = (data.Sprites.ByName("spr_p"), back.Sprites.ByName("spr_p"));
        Assert.Equal((mine.Width, mine.Height, State(mine)), (read.Width, read.Height, State(read)));
        Assert.Equal(mine.CollisionMasks.Select(m => m.Data), read.CollisionMasks.Select(m => m.Data));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABiggerPictureKeepsTheCollisionBoxAroundTheOriginAndTheFileReadsBack(bool modern)
    {
        var (data, history, sprite) = Player(modern);
        using var owned = data;
        var masksBefore = sprite.CollisionMasks.Select(m => (m.Data.ToArray(), m.Width, m.Height)).ToList();
        var before = (sprite.Width, sprite.Height, State(sprite), sprite.Textures[0].Texture);

        history.Execute(FramesImportCommand.Build(data, "spr_p", [Solid(24, 32, Blue)], true, change: SpriteSizeChange.Default));

        // bottom center: the old art moves by (4, 16), and the origin and the box with it
        Assert.Equal((24u, 32u), (sprite.Width, sprite.Height));
        Assert.Equal((8, 24, 15, 31, 2u, 12, 32), State(sprite));
        Assert.Equal((-4, -8, 3, -1), (sprite.MarginLeft - sprite.OriginX, sprite.MarginTop - sprite.OriginY, sprite.MarginRight - sprite.OriginX, sprite.MarginBottom - sprite.OriginY));
        var mask = Assert.Single(sprite.CollisionMasks);
        var (width, height) = sprite.CalculateMaskDimensions(data);
        Assert.Equal((width, height, (width + 7) / 8 * height), (mask.Width, mask.Height, mask.Data.Length));
        var (left, top) = modern ? (8, 24) : (0, 0);
        Assert.True(Solid(mask, 8 - left, 24 - top)); // the old body, not the whole blue picture
        if (!modern) Assert.False(Solid(mask, 0, 0));

        AssertReadsBack(data);

        history.Undo();
        Assert.Equal(before, (sprite.Width, sprite.Height, State(sprite), sprite.Textures[0].Texture));
        Assert.Equal(masksBefore, [.. sprite.CollisionMasks.Select(m => (m.Data.ToArray(), m.Width, m.Height))], new MaskComparer());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FitGivesTheBoxTheWholeNewPictureAndTopLeftKeepsTheOrigin(bool modern)
    {
        var (data, history, sprite) = Player(modern);
        using var owned = data;
        history.Execute(FramesImportCommand.Build(data, "spr_p", [Solid(24, 32, Blue)], true, change: new SpriteSizeChange(false, SizeAnchor.TopLeft)));
        Assert.Equal((0, 0, 23, 31, 2u, 8, 16), State(sprite));
        var mask = Assert.Single(sprite.CollisionMasks);
        Assert.Equal((24, 32), (mask.Width, mask.Height));
        Assert.True(Solid(mask, 0, 0) && Solid(mask, 23, 31));
        AssertReadsBack(data);
    }

    [Fact]
    public void FramesOfTheSpritesSizeKeepTheBoxAndReadTheMasksFromTheNewPictures()
    {
        var (data, history, sprite) = Player(false);
        using var owned = data;
        var before = State(sprite);
        history.Execute(FramesImportCommand.Build(data, "spr_p", [Solid(16, 16, Blue)], true));
        Assert.Equal(before, State(sprite));
        Assert.True(Solid(sprite.CollisionMasks[0], 0, 0));
    }

    [Theory]
    [InlineData(SizeAnchor.BottomCenter, 16, 16, 24, 32, 4, 16)]
    [InlineData(SizeAnchor.Center, 16, 16, 24, 32, 4, 8)]
    [InlineData(SizeAnchor.TopLeft, 16, 16, 24, 32, 0, 0)]
    [InlineData(SizeAnchor.BottomCenter, 16, 16, 10, 12, -3, -4)]
    public void TheAnchorSaysWhereTheOldArtAndTheOriginGo(SizeAnchor anchor, int fromWidth, int fromHeight, int toWidth, int toHeight, int x, int y) =>
        Assert.Equal((x, y), new SpriteSizeChange(true, anchor).Offset(fromWidth, fromHeight, toWidth, toHeight));

    [Fact]
    public void ASmallerPictureKeepsTheBoxInsideTheSprite()
    {
        var (data, history, sprite) = Player(true);
        using var owned = data;
        history.Execute(FramesImportCommand.Build(data, "spr_p", [Solid(10, 12, Blue)], true));
        // bottom center moves the art by (-3, -4): the body is at 1..8 across and 4..11 down
        Assert.Equal((1, 4, 8, 11, 2u, 5, 12), State(sprite));
        Assert.Equal((8, 8), (sprite.CollisionMasks[0].Width, sprite.CollisionMasks[0].Height));
        AssertReadsBack(data);
    }

    [Fact]
    public void GrowingTheSpriteFromOneFrameMovesTheOtherFramesByTheAnchor()
    {
        var (data, history, sprite) = Player(false, frames: 2);
        using var owned = data;
        var before = State(sprite);
        history.Execute(FramePicture.ReplaceFrameWith(data, "spr_p", 0, Solid(24, 20, Blue), ReplaceSizePolicy.OwnSize, SpriteSizeChange.Default));
        Assert.Equal((24u, 20u), (sprite.Width, sprite.Height));
        Assert.Equal((8, 12, 15, 19, 2u, 12, 20), State(sprite));
        var other = FramePicture.ReadFull(data, "spr_p", 1);
        Assert.Equal((Red, default(Rgba)), (other.Get(8, 12), other.Get(7, 12))); // the body of frame 1 moved by (4, 4) with the origin
        Assert.Equal(Blue, FramePicture.ReadFull(data, "spr_p", 0).Get(0, 0));
        AssertReadsBack(data);
        history.Undo();
        Assert.Equal((16u, 16u, before), (sprite.Width, sprite.Height, State(sprite)));
        Assert.Equal(Red, FramePicture.ReadFull(data, "spr_p", 1).Get(4, 8));
    }

    [Theory]
    [InlineData(MaskMode.Full, true, 0, 0, 23, 31)]
    [InlineData(MaskMode.Full, false, 0, 0, 23, 31)]
    [InlineData(MaskMode.Automatic, true, 8, 24, 15, 31)]
    [InlineData(MaskMode.Automatic, false, 8, 24, 15, 31)]
    public void AnEditImageCanvasGrowthGivesAFullBoxTheWholePictureAndMovesAnAutomaticOne(MaskMode mode, bool keep, int left, int top, int right, int bottom)
    {
        var (data, history, sprite) = Player(true);
        using var owned = data;
        history.Execute(new SpriteMaskCommand("spr_p", mode, MaskShape.Precise, default));
        var before = (State(sprite), sprite.CollisionMasks[0].Data.ToArray());
        history.Execute(SpriteResize.Build(data, "spr_p", 0, new ResizeSpec(false, 24, 32, 1, 2) { KeepBox = keep }, true, null));
        Assert.Equal((24u, 32u, 12, 32, (uint)mode), (sprite.Width, sprite.Height, sprite.OriginX, sprite.OriginY, sprite.BBoxMode));
        Assert.Equal((left, top, right, bottom), (sprite.MarginLeft, sprite.MarginTop, sprite.MarginRight, sprite.MarginBottom));
        Assert.Equal((right - left + 1, bottom - top + 1), (sprite.CollisionMasks[0].Width, sprite.CollisionMasks[0].Height)); // from 2024.6 the mask covers the box
        AssertReadsBack(data);
        history.Undo();
        Assert.Equal(before, (State(sprite), [.. sprite.CollisionMasks[0].Data]), new StateComparer());
    }

    [Theory]
    [InlineData(true, 5)]
    [InlineData(true, 2)]
    [InlineData(false, 5)]
    [InlineData(false, 2)]
    [InlineData(null, 5)]
    [InlineData(null, 2)]
    public void AMaskPerFrameFollowsANewFrameCount(bool? keep, int count)
    {
        // null: frames of the sprite's size
        var (data, history, sprite) = Player(true, frames: 3);
        using var owned = data;
        history.Execute(new SpriteMaskCommand("spr_p", MaskMode.Manual, MaskShape.PrecisePerFrame, new MaskBox(4, 8, 11, 15)));
        history.Execute(new ImportMaskCommand("spr_p", 0, new byte[sprite.CollisionMasks[0].Data.Length])); // a hand-made empty mask on frame 0
        var before = sprite.CollisionMasks.Select(m => (m.Data.ToArray(), m.Width, m.Height)).ToList();
        var entries = sprite.CollisionMasks.ToList();
        var size = keep is null ? 16 : 24;
        history.Execute(FramesImportCommand.Build(data, "spr_p", [.. Enumerable.Repeat(Solid(size, size, Blue), count)], true, change: new SpriteSizeChange(keep ?? true, SizeAnchor.BottomCenter)));
        Assert.Equal(count, sprite.CollisionMasks.Count);
        var (width, height) = sprite.CalculateMaskDimensions(data);
        Assert.All(sprite.CollisionMasks, m => Assert.Equal((width, height, (width + 7) / 8 * height), (m.Width, m.Height, m.Data.Length)));
        // a kept box keeps the masks of the old frames; new slots, and every mask otherwise, are read from the new blue frames
        Assert.Equal(keep != true, Solid(sprite.CollisionMasks[0], 0, 0));
        Assert.All(sprite.CollisionMasks.Skip(1), m => Assert.True(Solid(m, 0, 0)));
        AssertReadsBack(data);
        history.Undo();
        Assert.Equal(entries, sprite.CollisionMasks);
        Assert.Equal(before, [.. sprite.CollisionMasks.Select(m => (m.Data.ToArray(), m.Width, m.Height))], new MaskComparer());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnAutomaticBoxMovesWithTheArtAndKeepsItsMode(bool modern)
    {
        var (data, history, sprite) = Player(modern);
        using var owned = data;
        history.Execute(new SpriteMaskCommand("spr_p", MaskMode.Automatic, MaskShape.Precise, default));
        Assert.Equal((4, 8, 11, 15, 0u, 8, 16), State(sprite));
        history.Execute(FramesImportCommand.Build(data, "spr_p", [Solid(24, 32, Blue)], true));
        Assert.Equal((8, 24, 15, 31, 0u, 12, 32), State(sprite));
        var mask = sprite.CollisionMasks[0];
        var (left, top) = modern ? (8, 24) : (0, 0);
        Assert.True(Solid(mask, 8 - left, 24 - top) && Solid(mask, 15 - left, 31 - top));
        AssertReadsBack(data);
    }

    [Fact]
    public void ALockedOriginStaysWhileTheBoxMovesWithTheArt()
    {
        var (data, history, sprite) = Player(true);
        using var owned = data;
        history.Execute(FramesImportCommand.Build(data, "spr_p", [Solid(24, 32, Blue)], true, change: SpriteSizeChange.Default with { LockedOrigins = ["spr_p"] }));
        Assert.Equal((8, 24, 15, 31, 2u, 8, 16), State(sprite));
    }

    [Fact]
    public void ABlankFrameGetsAnEmptyMaskAndAnEmptySlotStaysASlot()
    {
        var (data, history, sprite) = Player(true, frames: 2);
        using var owned = data;
        history.Execute(new SpriteMaskCommand("spr_p", MaskMode.Manual, MaskShape.PrecisePerFrame, new MaskBox(4, 8, 11, 15)));
        history.Execute(FrameListCommand.AddBlank(sprite, 0));
        Assert.Equal(3, sprite.CollisionMasks.Count);
        Assert.All(sprite.CollisionMasks[1].Data, b => Assert.Equal(0, b));
        Assert.True(Solid(sprite.CollisionMasks[0], 0, 0));
        history.Undo();

        // a frame whose mask slot holds no bytes keeps a slot of its own when it is copied, and its slot comes back when it is removed and undone
        var entries = sprite.CollisionMasks.ToList();
        sprite.CollisionMasks[1].Data = null!;
        history.Execute(new FrameListCommand("spr_p", FrameListCommand.Duplicate, 1));
        Assert.Equal(3, sprite.CollisionMasks.Count);
        history.Undo();
        history.Execute(new FrameListCommand("spr_p", FrameListCommand.Remove, 1));
        Assert.Single(sprite.CollisionMasks);
        history.Undo();
        Assert.Equal(entries, sprite.CollisionMasks);
    }

    [Fact]
    public void GrowingFromOneFrameKeepsTheFramesThatReachPastTheBox()
    {
        var (data, history, _) = Player(true, frames: 2);
        using var owned = data;
        history.Execute(new FrameOwnPictureCommand("spr_p", 1, FramePicture.ToPng(Solid(4, 4, Red)), (14, 14))); // reaches 2 pixels past the 16 x 16 box
        history.Execute(FramePicture.ReplaceFrameWith(data, "spr_p", 0, Solid(24, 20, Blue), ReplaceSizePolicy.OwnSize, SpriteSizeChange.Default));
        var other = FramePicture.ReadFull(data, "spr_p", 1);
        Assert.Equal((Red, Red), (other.Get(18, 18), other.Get(21, 21))); // moved by (4, 4) with nothing cut off
    }

    [Fact]
    public void AddingAndRemovingFramesKeepsOneMaskAFrame()
    {
        var (data, history, sprite) = Player(true, frames: 2);
        using var owned = data;
        history.Execute(new SpriteMaskCommand("spr_p", MaskMode.Manual, MaskShape.PrecisePerFrame, new MaskBox(4, 8, 11, 15)));
        var entries = sprite.CollisionMasks.ToList();
        history.Execute(new FrameListCommand("spr_p", FrameListCommand.Duplicate, 0));
        Assert.Equal(3, sprite.CollisionMasks.Count);
        Assert.Equal(entries[0].Data, sprite.CollisionMasks[1].Data);
        history.Execute(new FrameListCommand("spr_p", FrameListCommand.Remove, 2));
        Assert.Equal(2, sprite.CollisionMasks.Count);
        AssertReadsBack(data);
        history.Undo();
        history.Undo();
        Assert.Equal(entries, sprite.CollisionMasks);
        history.Execute(FramesImportCommand.Build(data, "spr_p", [Solid(16, 16, Blue)], false));
        Assert.Equal(3, sprite.CollisionMasks.Count);
        Assert.Equal(entries[0].Data, sprite.CollisionMasks[0].Data); // the old frames keep their masks
        Assert.True(Solid(sprite.CollisionMasks[2], 0, 0));
        history.Undo();
        Assert.Equal(entries, sprite.CollisionMasks);
    }

    [Fact]
    public async Task ReplaceFramesFromFilesAsksOnceForABiggerPictureAndAppliesTheAnswer()
    {
        using var dir = new TempDir();
        string path;
        var (data, _, _) = Player(true);
        using (data) path = TestData.Write(dir.File("data.win"), data);
        var picture = dir.File("spr_p_0.png");
        using (var image = new MagickImage(MagickColors.Blue, 24, 32)) await image.WriteAsync(picture, MagickFormat.Png, TestContext.Current.CancellationToken);
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                window.Show();
                var asked = new List<SpriteResized>();
                window.SizeChangeChooser = r => { asked.Add(r); return Task.FromResult<SpriteSizeChange?>(new SpriteSizeChange(false, SizeAnchor.TopLeft)); };
                await window.OpenAsync(path);
                for (var i = 0; i < 300 && window.Workspaces.Current is null; i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(10);
                }

                var workspace = window.Workspaces.Current!;
                window.Docking.OpenTab("resource", ResourceTypes.KeyOf("sprites", "spr_p"), false);
                for (var i = 0; i < 10; i++) { await Task.Delay(50); Dispatcher.UIThread.RunJobs(); }
                await window.ReplaceFramesFromFilesAsync([picture]);
                Assert.Equal([new SpriteResized("spr_p", 16, 16, 24, 32)], asked);
                var sprite = workspace.Data.Sprites.ByName("spr_p");
                Assert.Equal((0, 0, 23, 31, 2u, 8, 16), State(sprite));
                workspace.Undo();
                Assert.Equal((4, 8, 11, 15, 2u, 8, 16), State(sprite));
            }
            finally
            {
                window.Workspaces.Close();
                window.Close();
            }
        });
    }

    private sealed class MaskComparer : IEqualityComparer<(byte[] Data, int Width, int Height)>
    {
        public bool Equals((byte[] Data, int Width, int Height) a, (byte[] Data, int Width, int Height) b) => a.Data.SequenceEqual(b.Data) && (a.Width, a.Height) == (b.Width, b.Height);

        public int GetHashCode((byte[] Data, int Width, int Height) obj) => HashCode.Combine(obj.Width, obj.Height);
    }

    private sealed class StateComparer : IEqualityComparer<((int, int, int, int, uint, int, int) State, byte[] Mask)>
    {
        public bool Equals(((int, int, int, int, uint, int, int) State, byte[] Mask) a, ((int, int, int, int, uint, int, int) State, byte[] Mask) b) => a.State == b.State && a.Mask.SequenceEqual(b.Mask);

        public int GetHashCode(((int, int, int, int, uint, int, int) State, byte[] Mask) obj) => obj.State.GetHashCode();
    }
}
