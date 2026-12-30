#pragma warning disable CA2000 // model objects and bitmaps made for a check only
using Avalonia.Controls;
using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.Util;
using G3MStudio.Core.Workspace;
using G3MStudio.Editor;
using G3MStudio.Rooms;
using ImageMagick;

namespace G3MStudio.Tests;

/// <summary>The still picture of a sprite is its first frame that is not fully transparent, unless the setting asks for frame 0.</summary>
[Collection("SpritePreview")]
public sealed class SpritePreviewTests
{
    // A 64 x 64 page that is transparent except for a red square at (32, 0): the rectangle at x = 0 is empty, the one at x = 32 is visible.
    private static GameMakerData Page()
    {
        var data = GameMakerData.CreateNew2026LTS();
        using var canvas = new MagickImage(MagickColors.Transparent, 64, 64);
        using var red = new MagickImage(MagickColors.Red, 16, 16);
        canvas.Composite(red, 32, 0, CompositeOperator.Over);
        data.EmbeddedTextures.Add(new GameMakerEmbeddedTexture
        {
            TextureData = new GameMakerEmbeddedTexture.TexData { Image = GMImage.FromMagickImage(canvas).ConvertToPng() },
            TextureWidth = 64,
            TextureHeight = 64,
            Name = new GameMakerString("Texture 0"),
        });
        return data;
    }

    private static GameMakerSprite.TextureEntry Frame(GameMakerData data, bool visible, ushort box = 16) => new()
    {
        Texture = new GameMakerTexturePageItem
        {
            TexturePage = data.EmbeddedTextures[0],
            SourceX = (ushort)(visible ? 32 : 0),
            SourceWidth = 16,
            SourceHeight = 16,
            TargetWidth = 16,
            TargetHeight = 16,
            BoundingWidth = box,
            BoundingHeight = box,
        },
    };

    private static GameMakerSprite Sprite(GameMakerData data, params bool[] visible)
    {
        var sprite = new GameMakerSprite { Name = new GameMakerString("spr") };
        foreach (var v in visible) sprite.Textures.Add(Frame(data, v));
        return sprite;
    }

    [Fact]
    public void ATransparentFirstFrameIsSkipped()
    {
        var sprite = Sprite(Page(), false, false, true, true);
        Assert.Equal(2, SpritePreview.FrameOf(sprite));
        Assert.Same(sprite.Textures[2].Texture, SpritePreview.ItemOf(sprite));
    }

    [Fact]
    public void AVisibleFirstFrameStaysFirst() => Assert.Equal(0, SpritePreview.FrameOf(Sprite(Page(), true, false)));

    [Fact]
    public void AnAllTransparentSpriteFallsBackToFrameZero() => Assert.Equal(0, SpritePreview.FrameOf(Sprite(Page(), false, false, false)));

    [Fact]
    public void ASingleFrameAndAnEmptySpriteNeedNoScan()
    {
        var data = Page();
        Assert.Equal(0, SpritePreview.FrameOf(Sprite(data, false)));
        Assert.Equal(0, SpritePreview.FrameOf(Sprite(data)));
        Assert.Null(SpritePreview.ItemOf(Sprite(data)));
    }

    [Fact]
    public void OnlyTheFirstFramesAreScanned()
    {
        var data = Page();
        var flags = new bool[100];
        flags[SpritePreview.ScanLimit - 1] = true;
        Assert.Equal(SpritePreview.ScanLimit - 1, SpritePreview.FrameOf(Sprite(data, flags)));
        flags[SpritePreview.ScanLimit - 1] = false;
        flags[SpritePreview.ScanLimit] = true;
        Assert.Equal(0, SpritePreview.FrameOf(Sprite(data, flags)));
    }

    [Fact]
    public void AnEditOfAFrameOrOfThePageMakesTheCachedAnswerStale()
    {
        var data = Page();
        var sprite = Sprite(data, false, true);
        Assert.Equal(1, SpritePreview.FrameOf(sprite));
        Assert.Equal(1, SpritePreview.FrameOf(sprite)); // from the cache
        sprite.Textures[0] = Frame(data, true);
        Assert.Equal(0, SpritePreview.FrameOf(sprite));
        sprite.Textures[0] = Frame(data, false);
        Assert.Equal(1, SpritePreview.FrameOf(sprite));
        using var clear = new MagickImage(MagickColors.Transparent, 64, 64);
        data.EmbeddedTextures[0].TextureData.Image = GMImage.FromMagickImage(clear).ConvertToPng();
        Assert.Equal(0, SpritePreview.FrameOf(sprite));
    }

    [Fact]
    public void TheSettingOffGivesFrameZero()
    {
        var sprite = Sprite(Page(), false, true);
        SpritePreview.FirstVisible = false;
        try
        {
            Assert.Equal(0, SpritePreview.FrameOf(sprite));
            Assert.Same(sprite.Textures[0].Texture, SpritePreview.ItemOf(sprite));
            Assert.Same(sprite.Textures[0].Texture, ResourceThumbnails.ItemOf(sprite));
        }
        finally { SpritePreview.FirstVisible = true; }
        Assert.Same(sprite.Textures[1].Texture, ResourceThumbnails.ItemOf(sprite));
    }

    [Fact]
    public Task ThePlayerShowsTheFirstVisibleFrameByDefaultAndFrameZeroWithTheOptionOff() => HeadlessApp.Run(async () =>
    {
        using var textures = new TextureBitmaps();
        using var player = new PlayerHost(textures);
        var data = Page();
        // The frames differ in the size of their bounding box, so the size of the picture tells which frame was drawn.
        var sprite = new GameMakerSprite { Name = new GameMakerString("spr"), Width = 20, Height = 20 };
        sprite.Textures.Add(Frame(data, false, 20));
        sprite.Textures.Add(Frame(data, true, 24));
        Assert.Equal(new Avalonia.PixelSize(24, 24), await player.Still(sprite));
        SpritePreview.FirstVisible = false;
        try { Assert.Equal(new Avalonia.PixelSize(20, 20), await player.Still(sprite)); }
        finally { SpritePreview.FirstVisible = true; }
    });

    [Fact]
    public Task AFrameIsPlacedAtItsOffsetInTheBoundingBox() => HeadlessApp.Run(() =>
    {
        using var piece = new Avalonia.Media.Imaging.WriteableBitmap(new Avalonia.PixelSize(2, 1), new Avalonia.Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Unpremul);
        using (var at = piece.Lock()) System.Runtime.InteropServices.Marshal.Copy(new byte[] { 1, 2, 3, 255, 4, 5, 6, 255 }, 0, at.Address, 8);
        var item = new GameMakerTexturePageItem { SourceWidth = 2, SourceHeight = 1, TargetX = 1, TargetY = 2, TargetWidth = 2, TargetHeight = 1, BoundingWidth = 4, BoundingHeight = 3 };
        using var frame = (Avalonia.Media.Imaging.WriteableBitmap)SpritePreviewPlayer.Draw(piece, item, new GameMakerSprite());
        Assert.Equal(new Avalonia.PixelSize(4, 3), frame.PixelSize);
        using var pixels = frame.Lock();
        var row = new byte[16];
        System.Runtime.InteropServices.Marshal.Copy(pixels.Address + 2 * pixels.RowBytes, row, 0, 16);
        Assert.Equal(new byte[] { 0, 0, 0, 0, 1, 2, 3, 255, 4, 5, 6, 255, 0, 0, 0, 0 }, row);
        System.Runtime.InteropServices.Marshal.Copy(pixels.Address, row, 0, 16);
        Assert.All(row, b => Assert.Equal(0, b));
        return Task.CompletedTask;
    });

    private sealed class PlayerHost(TextureBitmaps textures) : IDisposable
    {
        private readonly SpritePreviewPlayer _player = new(textures);

        public async Task<Avalonia.PixelSize> Still(GameMakerSprite sprite)
        {
            var image = new Image();
            _player.Bind(sprite, image);
            _player.ShowFirst();
            await _player.FirstShown;
            return Assert.IsType<Avalonia.Media.Imaging.Bitmap>(image.Source, exactMatch: false).PixelSize;
        }

        public void Dispose() => _player.Stop();
    }
}
