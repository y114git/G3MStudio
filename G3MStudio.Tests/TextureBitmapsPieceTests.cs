using System.Runtime.InteropServices;
using Avalonia.Media.Imaging;
using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MStudio.Rooms;

namespace G3MStudio.Tests;

public sealed class TextureBitmapsPieceTests
{
    private static byte[] Pixels(Bitmap bitmap, int x, int y, int width, int height)
    {
        var pixels = new byte[width * height * 4];
        using var locked = ((WriteableBitmap)bitmap).Lock();
        for (var row = 0; row < height; row++) Marshal.Copy(locked.Address + (y + row) * locked.RowBytes + x * 4, pixels, row * width * 4, width * 4);
        return pixels;
    }

    [Fact]
    public async Task APieceIsTheItemsPictureCutFromItsPageAndAnEditOfThePageCutsItAgain()
    {
        using var data = TestData.Create(1, false);
        using (var gradient = new ImageMagick.MagickImage("gradient:red-blue", new ImageMagick.MagickReadSettings { Width = 64, Height = 64 }))
        {
            gradient.Alpha(ImageMagick.AlphaOption.Opaque);
#pragma warning disable CA2000 // the data model owns what is added to it
            data.EmbeddedTextures.Add(new GameMakerEmbeddedTexture { TextureData = new GameMakerEmbeddedTexture.TexData { Image = G3MLib.DataFile.Util.GMImage.FromMagickImage(gradient).ConvertToPng() }, TextureWidth = 64, TextureHeight = 64, Name = new GameMakerString("Texture 0") });
#pragma warning restore CA2000
        }

        var page = data.EmbeddedTextures[^1];
        using var item = new GameMakerTexturePageItem { TexturePage = page, SourceX = 10, SourceY = 20, SourceWidth = 16, SourceHeight = 8, TargetWidth = 16, TargetHeight = 8, BoundingWidth = 16, BoundingHeight = 8 };
        await HeadlessApp.Run(async () =>
        {
            using var textures = new TextureBitmaps();
            var piece = (await textures.GetPiecesAsync([item]))[item]!;
            Assert.Equal(new Avalonia.PixelSize(16, 8), piece.PixelSize);
            Assert.Equal(Pixels((await textures.GetAsync(page))!, 10, 20, 16, 8), Pixels(piece, 0, 0, 16, 8));
            Assert.True(textures.TryGetPiece(item, out var again));
            Assert.Same(piece, again);

            textures.Forget(page); // the page's pixels changed
            Assert.False(textures.TryGetPiece(item, out _));
            Assert.NotSame(piece, (await textures.GetPiecesAsync([item]))[item]);
        });
    }

    [Fact]
    public async Task ThePiecesOfOneRoomStayTogetherPastTheBudget()
    {
        using var data = TestData.Create(1, false);
        for (var i = 0; i < 3; i++) TestData.AddPage(data);
        var items = data.EmbeddedTextures.TakeLast(3).Select(page => new GameMakerTexturePageItem { TexturePage = page, SourceWidth = 32, SourceHeight = 32, TargetWidth = 32, TargetHeight = 32, BoundingWidth = 32, BoundingHeight = 32 }).ToList();
        await HeadlessApp.Run(async () =>
        {
            using var textures = new TextureBitmaps(null, 1); // smaller than any piece
            await textures.GetPiecesAsync(items.Take(2));
            Assert.True(textures.TryGetPiece(items[0], out _) && textures.TryGetPiece(items[1], out _));
            await textures.GetPiecesAsync([items[2]]);
            Assert.Equal(1, textures.Cached); // the next room pushes the older pieces out
        });
        foreach (var item in items) item.Dispose();
    }

    [Fact]
    public async Task ARoomKeepsThePiecesItFoundWhenCuttingTheOthersPushesThemOutOfTheCache()
    {
        using var data = TestData.Create(1, false);
        for (var i = 0; i < 2; i++) TestData.AddPage(data);
#pragma warning disable CA2000 // the data model owns what is added to it
        var backgrounds = data.EmbeddedTextures.TakeLast(2).Select(page => new GameMakerBackground { Texture = new GameMakerTexturePageItem { TexturePage = page, SourceWidth = 32, SourceHeight = 32, TargetWidth = 32, TargetHeight = 32, BoundingWidth = 32, BoundingHeight = 32 } }).ToList();
        GameMakerRoom Room(params GameMakerBackground[] used)
        {
            var room = new GameMakerRoom { Name = data.Strings.MakeString("room_" + used.Length, out _), Width = 64, Height = 64 };
            foreach (var background in used) room.Backgrounds.Add(new GameMakerRoom.Background { BackgroundDefinition = background, Enabled = true });
            data.Rooms.Add(room);
            return room;
        }

        var (first, both) = (Room(backgrounds[0]), Room(backgrounds[0], backgrounds[1]));
#pragma warning restore CA2000
        await HeadlessApp.Run(async () =>
        {
            using var textures = new TextureBitmaps(null, 1); // every new piece pushes the older ones out
            using var a = await RoomScene.BuildAsync(first, textures);
            using var b = await RoomScene.BuildAsync(both, textures);
            Assert.Equal((0, 2), (b.Skipped, b.Items.Count));
        });
    }

    [Fact]
    public async Task APieceAskedAfterTheFileClosedIsNoPictureAndNotAFailure()
    {
        using var data = TestData.Create(1, false);
        for (var i = 0; i < 2; i++) TestData.AddPage(data);
        var items = data.EmbeddedTextures.TakeLast(2).Select(page => new GameMakerTexturePageItem { TexturePage = page, SourceWidth = 8, SourceHeight = 8, TargetWidth = 8, TargetHeight = 8, BoundingWidth = 8, BoundingHeight = 8 }).ToList();
        var gate = new ModelLock();
        gate.Dispose(); // the workspace closed
        await HeadlessApp.Run(async () =>
        {
            using var textures = new TextureBitmaps(gate);
            var pieces = await textures.GetPiecesAsync(items);
            Assert.All(items, item => Assert.Null(pieces[item]));
            Assert.False(textures.TryGetPiece(items[0], out _)); // a later ask tries again
        });
    }
}
