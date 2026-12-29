using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.Util;
using G3MStudio.Core.ModPack;
using ImageMagick;

namespace G3MStudio.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class FingerprinterMemoryGroup
{
    public const string Name = "FingerprinterMemory";
}

/// <summary>Measures the whole heap, so it runs alone.</summary>
[Collection(FingerprinterMemoryGroup.Name)]
public sealed class FingerprinterMemoryTests
{

    [Fact]
    public void ComparingTileSetsOnManyPagesKeepsNoMorePagesThanItsBudget()
    {
        const int pages = 8, side = 2048; // 16 MB a page once decoded
        using var data = TestData.Create();
        using var canvas = new MagickImage(MagickColors.Red, side, side);
        var picture = GMImage.FromMagickImage(canvas).ConvertToQoi();
#pragma warning disable CA2000 // the data model owns what is added to it
        for (var i = 0; i < pages; i++)
        {
            var page = new GameMakerEmbeddedTexture { TextureData = new GameMakerEmbeddedTexture.TexData { Image = picture }, TextureWidth = side, TextureHeight = side };
            data.EmbeddedTextures.Add(page);
            var item = new GameMakerTexturePageItem { TexturePage = page, SourceWidth = 16, SourceHeight = 16, TargetWidth = 16, TargetHeight = 16, BoundingWidth = 16, BoundingHeight = 16 };
            data.TexturePageItems.Add(item);
            data.Backgrounds.Add(new GameMakerBackground { Name = data.Strings.MakeString($"ts_{i}"), Texture = item });
        }
#pragma warning restore CA2000

        using var print = new Fingerprinter(data) { PageBudget = 2L * side * side * 4 };
        Assert.NotNull(print.Of("tileSets", "ts_0"));
        var before = GC.GetTotalMemory(true);
        for (var i = 1; i < pages; i++) Assert.NotNull(print.Of("tileSets", $"ts_{i}"));

        Assert.InRange(GC.GetTotalMemory(true) - before, long.MinValue, 3L * side * side * 4);
    }
}
