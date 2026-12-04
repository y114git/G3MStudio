using G3MLib.DataFile;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

/// <summary>Loose pictures, JSON and GML as other tools export them: strips, frame numbers, renamed folders and names of code entries.</summary>
public sealed class LooseImportTests
{
    private static readonly Rgba Red = new(255, 0, 0, 255);

    private static void Picture(string path, int width, int height)
    {
        var picture = new PixelBuffer(width, height);
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++) picture.Set(x, y, Red);
        File.WriteAllBytes(path, FramePicture.ToPng(picture));
    }

    [Fact]
    public void AStripPictureBecomesASpriteWithThatManyFrames()
    {
        using var dir = new TempDir();
        using var data = TestData.Create(0);
        TestData.AddPage(data);
        Picture(dir.File("hero_strip4.png"), 32, 6);

        var item = Assert.Single(ResourceImport.Scan(data, [dir.File("hero_strip4.png")]).Items);
        Assert.Null(item.Refusal);
        Assert.Equal(("hero", (4, 8, 6)), (item.Name, item.Frames));
        new EditHistory(data).Execute(ResourceImport.Build(data, [(item, ImportAction.Add)], ImportParts.All).Command!);
        var sprite = data.Sprites.ByName("hero")!;
        Assert.Equal((4, 8u, 6u), (sprite.Textures.Count, sprite.Width, sprite.Height));
    }

    [Fact]
    public void ReplaceFramesTakesAStripPictureAsItsFrames()
    {
        using var dir = new TempDir();
        using var data = TestData.Create(0);
        TestData.AddPage(data);
        Picture(dir.File("hero_strip4.png"), 32, 6);

        var item = ResourceImport.FramesFor(data, "hero", [dir.File("hero_strip4.png")]);
        Assert.Null(item.Refusal);
        Assert.Equal((4, 8, 6), item.Frames);
    }

    [Fact]
    public void ReplaceFramesKeepsAPictureNamedLikeAnExistingSpriteAsOneFrame()
    {
        using var dir = new TempDir();
        using var data = TestData.Create(0);
        TestData.AddPage(data);
#pragma warning disable CA2000 // the data model owns what is added to it
        data.Sprites.Add(new G3MLib.DataFile.Models.GameMakerSprite { Name = data.Strings.MakeString("bg_strip4"), Width = 32, Height = 6 });
#pragma warning restore CA2000
        Picture(dir.File("bg_strip4.png"), 32, 6);

        var item = ResourceImport.FramesFor(data, "bg_strip4", [dir.File("bg_strip4.png")]);
        Assert.Null(item.Refusal);
        Assert.Equal((1, 32, 6), item.Frames);
        Assert.Equal(4, ResourceImport.FramesFor(data, "hero", [dir.File("bg_strip4.png")]).Frames?.Count); // another sprite's picture still splits
    }

    [Fact]
    public void AStripThatDoesNotSplitEvenlyIsRefused()
    {
        using var dir = new TempDir();
        using var data = TestData.Create(0);
        Picture(dir.File("hero_strip3.png"), 32, 6);
        Assert.Contains("does not split", Assert.Single(ResourceImport.Scan(data, [dir.File("hero_strip3.png")]).Items).Refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void FramesNumberedFromOneSayWhyTheyAreSeparateSprites()
    {
        using var dir = new TempDir();
        using var data = TestData.Create(0);
        Picture(dir.File("walk_1.png"), 4, 4);
        Picture(dir.File("walk_2.png"), 4, 4);

        var scan = ResourceImport.Scan(data, [dir.File("walk_1.png"), dir.File("walk_2.png")]);
        Assert.Equal(2, scan.Items.Count);
        Assert.Contains(scan.Ignored, line => line.StartsWith("walk: the frame numbers start at 1", StringComparison.Ordinal));
    }

    [Fact]
    public void ABrokenJsonRefusesOnlyItsOwnSprite()
    {
        using var dir = new TempDir();
        using var data = TestData.Create(0);
        Picture(dir.File("spr_a.png"), 4, 4);
        Picture(dir.File("spr_b.png"), 4, 4);
        File.WriteAllText(dir.File("spr_a.json"), "{ \"name\": ");

        var items = ResourceImport.Scan(data, [dir.File("spr_a.png"), dir.File("spr_b.png"), dir.File("spr_a.json")]).Items;
        Assert.Contains("not valid JSON", items.Single(i => i.Name == "spr_a").Refusal, StringComparison.Ordinal);
        Assert.Null(items.Single(i => i.Name == "spr_b").Refusal);
    }

    [Fact]
    public void AJsonThatHoldsNoObjectIsRefused()
    {
        using var dir = new TempDir();
        using var data = TestData.Create(0);
        Picture(dir.File("spr_a.png"), 4, 4);
        File.WriteAllText(dir.File("spr_a.json"), "[1, 2]");

        var item = Assert.Single(ResourceImport.Scan(data, [dir.File("spr_a.png"), dir.File("spr_a.json")]).Items);
        Assert.Contains("does not hold a JSON object", item.Refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void GmlNamedForAMissingCodeEntryIsNotMadeIntoAScript()
    {
        using var dir = new TempDir();
        using var data = TestData.Create(0);
        File.WriteAllText(dir.File("gml_Object_obj_none_Step_0.gml"), "x = 1;");
        var item = Assert.Single(ResourceImport.Scan(data, [dir.File("gml_Object_obj_none_Step_0.gml")]).Items);
        Assert.Equal("code", item.Type);
        Assert.Contains("no code entry", item.Refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void ARenamedSpriteFolderTakesItsFramesByNumber()
    {
        using var dir = new TempDir();
        using var data = TestData.Create(0);
        var folder = Directory.CreateDirectory(Path.Combine(dir.Path, "Sprites", "spr_new")).FullName;
        Picture(Path.Combine(folder, "spr_old_0.png"), 4, 4);
        Picture(Path.Combine(folder, "spr_old_1.png"), 4, 4);

        var item = Assert.Single(ResourceImport.Scan(data, [folder]).Items);
        Assert.Null(item.Refusal);
        Assert.Equal(("spr_new", 2), (item.Name, item.Pictures.Count));
    }
}
