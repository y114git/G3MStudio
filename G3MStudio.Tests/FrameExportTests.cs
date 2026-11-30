using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.Util;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Workspace;
using ImageMagick;

namespace G3MStudio.Tests;

/// <summary>Export Frames goes through the library's page grouped export and writes the same files as the picture per frame path did; the repack choices reach the repacker.</summary>
public sealed class FrameExportTests
{
    private static readonly MagickColor[] Colours = [MagickColors.Red, MagickColors.Lime, MagickColors.Blue, MagickColors.Yellow];

    // Two 64 x 64 pages in one texture group; the sprite has four 16 x 16 frames, the first two on page 0 and the last two on page 1.
    private static GameMakerData Build(int pages = 2)
    {
        var data = TestData.Create(0);
#pragma warning disable CA2000 // the data model owns what is added to it
        var group = new GameMakerTextureGroupInfo { Name = data.Strings.MakeString("tg_a") };
        data.TextureGroupInfo.Add(group);
        var sprite = new GameMakerSprite { Name = data.Strings.MakeString("spr_x"), Width = 16, Height = 16 };
        for (var page = 0; page < pages; page++)
        {
            using var canvas = new MagickImage(MagickColors.Transparent, 64, 64);
            for (var k = 0; k < 2; k++)
            {
                using var block = new MagickImage(Colours[page * 2 + k], 16, 16);
                canvas.Composite(block, k * 20, 0, CompositeOperator.Over);
            }

            var texture = new GameMakerEmbeddedTexture
            {
                TextureData = new GameMakerEmbeddedTexture.TexData { Image = GMImage.FromMagickImage(canvas).ConvertToPng() },
                TextureWidth = 64,
                TextureHeight = 64,
                Name = new GameMakerString($"Texture {page}"),
                TextureInfo = group,
            };
            data.EmbeddedTextures.Add(texture);
            group.TexturePages.Add(new(texture));
            for (var k = 0; k < 2; k++)
            {
                var item = new GameMakerTexturePageItem { TexturePage = texture, SourceX = (ushort)(k * 20), SourceWidth = 16, SourceHeight = 16, TargetWidth = 16, TargetHeight = 16, BoundingWidth = 16, BoundingHeight = 16 };
                data.TexturePageItems.Add(item);
                sprite.Textures.Add(new GameMakerSprite.TextureEntry { Texture = item });
            }
        }
#pragma warning restore CA2000
        data.Sprites.Add(sprite);
        return data;
    }

    [Fact]
    public async Task ExportingFramesOnTwoPagesWritesTheSameFilesAndPicturesAsOneFramePerPicture()
    {
        using var dir = new TempDir();
        using var data = Build();
        var jobs = FramePicture.ExportJobs(data, "spr_x", dir.File("out"));
        Directory.CreateDirectory(dir.File("out"));
        FramePicture.ExportFrames(jobs, null, null, TestContext.Current.CancellationToken);

        Assert.Equal(["spr_x_0.png", "spr_x_1.png", "spr_x_2.png", "spr_x_3.png"], Directory.GetFiles(dir.File("out")).Select(Path.GetFileName).Order());
        for (var i = 0; i < 4; i++)
        {
            var written = FramePicture.FromBytes(await File.ReadAllBytesAsync(Path.Combine(dir.File("out"), $"spr_x_{i}.png"), TestContext.Current.CancellationToken));
            var expected = FramePicture.Read(data, "spr_x", i);
            Assert.Equal((expected.Width, expected.Height), (written.Width, written.Height));
            Assert.True(expected.Data.AsSpan().SequenceEqual(written.Data), $"frame {i} differs");
        }
    }

    [Fact]
    public void ASmallerPageSizeInTheChoicesGivesMorePages()
    {
        using var data = Build();
        var repacker = new TexturePageRepacker(data);
        var roomy = repacker.Plan(new RepackChoices { MaxPageSize = 256 }.ToOptions(), cancellationToken: TestContext.Current.CancellationToken);
        var tight = repacker.Plan(new RepackChoices { MaxPageSize = 16, Border = 0 }.ToOptions(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(tight.PageCount.After > roomy.PageCount.After, $"{tight.PageCount.After} pages at 16, {roomy.PageCount.After} at 256");
        Assert.All(tight.Pages, p => Assert.True(p.Width <= 16 && p.Height <= 16));

        // Only the chosen group is packed.
#pragma warning disable CA2000 // never added to the data model, so there is nothing to release
        var other = new GameMakerTextureGroupInfo { Name = data.Strings.MakeString("tg_none") };
#pragma warning restore CA2000
        Assert.Equal(0, repacker.Plan(new RepackChoices().ToOptions(other), cancellationToken: TestContext.Current.CancellationToken).GroupCount);
        Assert.Equal(1, repacker.Plan(new RepackChoices().ToOptions(data.TextureGroupInfo[0]), cancellationToken: TestContext.Current.CancellationToken).GroupCount);
    }
}
