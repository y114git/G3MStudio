using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

/// <summary>
/// An edit that makes a page or a page item brings back the same objects on redo, so a later edit (a texture fit) that is redone after it still writes to
/// pictures that are in the file: undo twice, redo twice keeps the later picture, and the file writes and reads back.
/// </summary>
public sealed class RedoSameObjectsTests
{
    private static readonly Rgba Red = new(255, 0, 0, 255);

    private static byte[] Solid(int width, int height, Rgba colour)
    {
        var picture = new PixelBuffer(width, height);
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++) picture.Set(x, y, colour);
        return FramePicture.ToPng(picture);
    }

    // The edit, then a fit of a 30 x 20 red picture on what it made; undo both, redo both.
    private static void FitAfterAndCycle(GameMakerData data, EditCommand edit, string type, string name, int frame, Func<GameMakerTexturePageItem> item)
    {
        var history = new EditHistory(data);
        history.Execute(edit);
        history.Execute(new TextureFitCommand(type, name, frame, Solid(30, 20, Red)));
        history.Undo();
        history.Undo();
        history.Redo();
        history.Redo();

        var picture = item();
        Assert.Contains(picture, data.TexturePageItems);
        var pixels = PagePixels.Read(picture.TexturePage, picture.SourceX, picture.SourceY, picture.SourceWidth, picture.SourceHeight);
        Assert.Equal((30, 20, Red, Red), (pixels.Width, pixels.Height, pixels.Get(0, 0), pixels.Get(29, 19)));
        var pages = data.EmbeddedTextures.ToHashSet();
        Assert.All(data.TexturePageItems, i => Assert.Contains(i.TexturePage, pages));
        using var back = GameMakerIO.Read(new MemoryStream(TestData.Bytes(data)));
        Assert.Equal(data.EmbeddedTextures.Count, back.EmbeddedTextures.Count);
    }

    private static GameMakerTexturePageItem Frame(GameMakerData data, string sprite, int frame) => data.Sprites.First(s => s.Name.Content == sprite).Textures[frame].Texture!;

    [Fact]
    public void NewSprite()
    {
        using var data = CopyResourcesTests.Source();
        FitAfterAndCycle(data, ResourceTemplates.New(data, "sprites", "spr_new"), "sprites", "spr_new", 0, () => Frame(data, "spr_new", 0));
    }

    [Fact]
    public void NewFontSheet()
    {
        using var data = CopyResourcesTests.Source();
        FitAfterAndCycle(data, ResourceTemplates.New(data, "fonts", "fnt_new"), "fonts", "fnt_new", 0, () => data.Fonts.First(f => f.Name.Content == "fnt_new").Texture);
    }

    [Fact]
    public void NewFontFromAFileOnAGrownSheet()
    {
        using var data = CopyResourcesTests.Source();
        FitAfterAndCycle(data, ResourceTemplates.NewFont(data, "fnt_vt", File.ReadAllBytes(Corpus.Font)), "fonts", "fnt_vt", 0, () => data.Fonts.First(f => f.Name.Content == "fnt_vt").Texture);
    }

    [Fact]
    public void FrameOwnPicture()
    {
        using var data = CopyResourcesTests.Source();
        FitAfterAndCycle(data, new FrameOwnPictureCommand("spr_a", 0, Solid(20, 20, new Rgba(0, 0, 255, 255))), "sprites", "spr_a", 0, () => Frame(data, "spr_a", 0));
    }

    [Fact]
    public void FramesImport()
    {
        using var data = CopyResourcesTests.Source();
        FitAfterAndCycle(data, new FramesImportCommand("spr_a", [Solid(32, 32, new Rgba(0, 0, 255, 255))], false), "sprites", "spr_a", 1, () => Frame(data, "spr_a", 1));
    }

    [Fact]
    public void SpriteFromArea()
    {
        using var data = CopyResourcesTests.Source();
        var page = data.EmbeddedTextures.First(t => t.TextureData?.Image is { Width: >= 64, Height: >= 64 }).Name.Content!;
        FitAfterAndCycle(data, new SpriteFromAreaCommand(page, (1, 1, 3, 5), SpriteFromAreaCommand.NewSprite, "spr_area"), "sprites", "spr_area", 0, () => Frame(data, "spr_area", 0));
    }
}
