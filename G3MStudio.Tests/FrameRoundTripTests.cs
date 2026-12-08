using G3MLib.DataFile;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

/// <summary>
/// Frames stored trimmed (a drawn part at an offset in the sprite's box) keep their place through Export Frames, Import and Replace Frame,
/// whether they are exported at full size or trimmed.
/// </summary>
public sealed class FrameRoundTripTests
{
    private static readonly Rgba Red = new(255, 0, 0, 255), Blue = new(0, 0, 255, 255);

    private static PixelBuffer Solid(int width, int height, Rgba colour)
    {
        var picture = new PixelBuffer(width, height);
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++) picture.Set(x, y, colour);
        return picture;
    }

    // spr_t is 16x16 with two trimmed frames: a 4x3 red part at 2,3 and a 5x2 blue part at 7,9.
    private static GameMakerData Trimmed()
    {
        var data = TestData.Create(0);
        TestData.AddPage(data);
        var history = new EditHistory(data);
        history.Execute(ResourceTemplates.NewSprite(data, "spr_t", [new PixelBuffer(16, 16), new PixelBuffer(16, 16)]));
        history.Execute(new FrameOwnPictureCommand("spr_t", 0, FramePicture.ToPng(Solid(4, 3, Red)), (2, 3)));
        history.Execute(new FrameOwnPictureCommand("spr_t", 1, FramePicture.ToPng(Solid(5, 2, Blue)), (7, 9)));
        return data;
    }

    // What the game draws for a frame: its stored part at its offset on the sprite's canvas.
    private static Rgba[] Drawn(GameMakerData data, string sprite, int frame)
    {
        var item = data.Sprites.ByName(sprite)!.Textures[frame].Texture!;
        var canvas = new PixelBuffer(16, 16);
        canvas.Place(FramePicture.Read(data, sprite, frame), item.TargetX, item.TargetY, blend: false);
        return [.. Enumerable.Range(0, 256).Select(i => canvas.Get(i % 16, i / 16))];
    }

    private static List<string> Export(GameMakerData data, string folder, bool fullSize)
    {
        Directory.CreateDirectory(folder);
        var jobs = FramePicture.ExportJobs(data, "spr_t", folder);
        FramePicture.ExportFrames(jobs, fullSize ? FramePicture.FullCanvas(data.Sprites.ByName("spr_t")) : null, null, TestContext.Current.CancellationToken);
        return [.. jobs.Select(j => j.Path)];
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FramesExportedAtEitherSizeComeBackToTheirPlace(bool fullSize)
    {
        using var dir = new TempDir();
        using var data = Trimmed();
        var before = new[] { Drawn(data, "spr_t", 0), Drawn(data, "spr_t", 1) };
        var files = Export(data, dir.File("out"), fullSize);
        Assert.Equal(fullSize ? (16, 16) : (4, 3), Size(files[0]));

        // Replace Frames from Files reads them back onto the sprite they came from.
        var item = ResourceImport.FramesFor(data, "spr_t", files);
        Assert.Null(item.Refusal);
        Assert.Equal((2, 16, 16), item.Frames);
        var build = ResourceImport.Build(data, [(item, ImportAction.Replace)], ImportParts.Pictures);
        Assert.Null(build.Command); // the same frames, so nothing changes
        Assert.Equal(1, build.Unchanged);
        Assert.Equal(before[0], Drawn(data, "spr_t", 0));
        Assert.Equal(before[1], Drawn(data, "spr_t", 1));
    }

    [Fact]
    public async Task ATrimmedFolderExportImportsAsANewSpriteWithEveryFrameInPlace()
    {
        using var dir = new TempDir();
        using (var source = Trimmed()) TestData.Write(dir.File("a.win"), source);
        var userData = new UserData(dir.File("user"));
        using var workspace = await new WorkspaceService(userData, RecentFiles.Load(userData)).OpenAsync(dir.File("a.win"), cancellationToken: TestContext.Current.CancellationToken);
        await ResourceTransfer.ExportAllAsync(workspace, dir.File("export"), null, TestContext.Current.CancellationToken);
        var folder = Path.Combine(dir.File("export"), "Sprites", "spr_t");
        Assert.Equal((4, 3), Size(Path.Combine(folder, "spr_t_0.png"))); // the library writes the stored part only
        var before = new[] { Drawn(workspace.Data, "spr_t", 0), Drawn(workspace.Data, "spr_t", 1) };

        using var target = TestData.Create(0);
        TestData.AddPage(target);
        var item = Assert.Single(ResourceImport.Scan(target, [folder]).Items);
        Assert.Null(item.Refusal);
        new EditHistory(target).Execute(ResourceImport.Build(target, [(item, ImportAction.Add)], ImportParts.All).Command!);
        var sprite = target.Sprites.ByName("spr_t")!;
        Assert.Equal((16u, 16u), (sprite.Width, sprite.Height));
        Assert.Equal(before[0], Drawn(target, "spr_t", 0));
        Assert.Equal(before[1], Drawn(target, "spr_t", 1));
    }

    [Fact]
    public void ReplaceFramesWithAnotherCountOfTrimmedPicturesIsRefused()
    {
        using var dir = new TempDir();
        using var data = Trimmed();
        var files = Enumerable.Range(0, 3).Select(i => dir.File($"spr_t_{i}.png")).ToList();
        foreach (var file in files) File.WriteAllBytes(file, FramePicture.ToPng(Solid(4, 3, Red)));

        Assert.Contains("3 pictures", ResourceImport.FramesFor(data, "spr_t", files).Refusal, StringComparison.Ordinal);
        // The same count is matched frame by frame, and pictures of the whole sprite fit any count.
        Assert.Null(ResourceImport.FramesFor(data, "spr_t", files[..2]).Refusal);
        foreach (var file in files) File.WriteAllBytes(file, FramePicture.ToPng(Solid(16, 16, Blue)));
        Assert.Null(ResourceImport.FramesFor(data, "spr_t", files).Refusal);
    }

    [Fact]
    public void AFrameThatDoesNotFitTheRecordedSpriteIsRefusedWithTheReason()
    {
        using var dir = new TempDir();
        using var data = TestData.Create(0);
        var folder = Directory.CreateDirectory(Path.Combine(dir.Path, "Sprites", "spr_n")).FullName;
        File.WriteAllBytes(Path.Combine(folder, "spr_n_0.png"), FramePicture.ToPng(Solid(4, 3, Red)));
        File.WriteAllBytes(Path.Combine(folder, "spr_n_1.png"), FramePicture.ToPng(Solid(5, 2, Red)));
        File.WriteAllText(Path.Combine(folder, "spr_n.json"), """{"name":"spr_n","width":16,"height":16,"textureFrames":[{"targetX":2,"targetY":3},{"targetX":14,"targetY":0}]}""");

        var item = Assert.Single(ResourceImport.Scan(data, [folder]).Items);
        Assert.Contains("does not fit", item.Refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void APictureOfTheWholeSpriteReplacesATrimmedFrameWithoutStretchingOrMovingIt()
    {
        using var data = Trimmed();
        var history = new EditHistory(data);
        var whole = Solid(16, 16, Blue);
        history.Execute(FramePicture.ReplaceFrameWith(data, "spr_t", 0, whole, FramePicture.ToPng(whole)));
        Assert.All(Drawn(data, "spr_t", 0), p => Assert.Equal(Blue, p));

        // A picture of the stored size is that frame read back: it stays at its offset.
        var part = Solid(5, 2, Red);
        history.Execute(FramePicture.ReplaceFrameWith(data, "spr_t", 1, part, FramePicture.ToPng(part)));
        var item = data.Sprites.ByName("spr_t")!.Textures[1].Texture!;
        Assert.Equal((7, 9, 5, 2), (item.TargetX, item.TargetY, item.TargetWidth, item.TargetHeight));
        Assert.Equal(Red, Drawn(data, "spr_t", 1)[9 * 16 + 7]);
    }

    [Fact]
    public void ASmallerPictureIsStretchedKeptOneToOneOrGivenItsOwnSpotAndEveryChoiceUndoes()
    {
        using var data = TestData.Create(0);
        TestData.AddPage(data);
        var history = new EditHistory(data);
        history.Execute(ResourceTemplates.NewSprite(data, "spr_c", [Solid(16, 16, Red)]));
        var small = Solid(8, 8, Blue);
        var file = FramePicture.ToPng(small);
        var clear = default(Rgba);

        history.Execute(FramePicture.ReplaceFrameWith(data, "spr_c", 0, small, ReplaceSizePolicy.Stretch));
        Assert.All(Drawn(data, "spr_c", 0), p => Assert.Equal(Blue, p));
        history.Undo();
        Assert.All(Drawn(data, "spr_c", 0), p => Assert.Equal(Red, p));

        history.Execute(FramePicture.ReplaceFrameWith(data, "spr_c", 0, small, ReplaceSizePolicy.Keep));
        var kept = Drawn(data, "spr_c", 0);
        Assert.Equal((Blue, Blue, clear), (kept[0], kept[7 * 16 + 7], kept[8 * 16 + 8]));
        history.Undo();

        history.Execute(FramePicture.ReplaceFrameWith(data, "spr_c", 0, small, ReplaceSizePolicy.OwnSize));
        var item = data.Sprites.ByName("spr_c")!.Textures[0].Texture!;
        Assert.Equal((8, 8), (item.TargetWidth, item.TargetHeight));
        history.Undo();
        Assert.Equal((16, 16), (data.Sprites.ByName("spr_c")!.Textures[0].Texture!.TargetWidth, data.Sprites.ByName("spr_c")!.Textures[0].Texture!.TargetHeight));
        Assert.All(Drawn(data, "spr_c", 0), p => Assert.Equal(Red, p));
    }

    [Fact]
    public void AFullCanvasExportOfATrimmedFrameReplacesItInPlaceWithoutAChoice()
    {
        using var dir = new TempDir();
        using var data = Trimmed();
        var before = Drawn(data, "spr_t", 0);
        var picture = FramePicture.FromBytes(File.ReadAllBytes(Export(data, dir.File("out"), true)[0]));
        Assert.False(FramePicture.SizeDiffers(data, "spr_t", 0, picture));
        new EditHistory(data).Execute(FramePicture.ReplaceFrameWith(data, "spr_t", 0, picture, ReplaceSizePolicy.Stretch));
        Assert.Equal(before, Drawn(data, "spr_t", 0));
    }

    [Fact]
    public void ALargerPictureCanGrowTheSpriteAndUndoPutsItsSizeBack()
    {
        using var data = TestData.Create(0);
        TestData.AddPage(data);
        var history = new EditHistory(data);
        history.Execute(ResourceTemplates.NewSprite(data, "spr_g", [Solid(16, 16, Red)]));
        var big = Solid(24, 20, Blue);
        history.Execute(FramePicture.ReplaceFrameWith(data, "spr_g", 0, big, ReplaceSizePolicy.OwnSize, SpriteSizeChange.Default));
        var sprite = data.Sprites.ByName("spr_g")!;
        Assert.Equal((24u, 20u), (sprite.Width, sprite.Height));
        Assert.Equal((24, 20), (sprite.Textures[0].Texture!.TargetWidth, sprite.Textures[0].Texture!.TargetHeight));
        history.Undo();
        Assert.Equal((16u, 16u), (sprite.Width, sprite.Height));
        Assert.Equal(16, sprite.Textures[0].Texture!.TargetWidth);

        // Keeping the pixels never changes the sprite, and a picture of the right size asks nothing.
        history.Execute(FramePicture.ReplaceFrameWith(data, "spr_g", 0, big, ReplaceSizePolicy.Keep));
        Assert.Equal((16u, 16u), (sprite.Width, sprite.Height));
        Assert.False(FramePicture.SizeDiffers(data, "spr_g", 0, Solid(16, 16, Red)));
    }

    [Fact]
    public void ScalingTheWholeSpriteScalesTrimmedFramesAsTheyAreDrawn()
    {
        using var data = Trimmed();
        var history = new EditHistory(data);
        history.Execute(SpriteResize.Build(data, "spr_t", 0, new ResizeSpec(true, 32, 32), true, null));
        var item = data.Sprites.ByName("spr_t")!.Textures[0].Texture!;
        Assert.Equal((0, 0, 32, 32), (item.TargetX, item.TargetY, item.TargetWidth, item.TargetHeight));
        var frame = FramePicture.ReadFull(data, "spr_t", 0);
        Assert.Equal(Red, frame.Get(5, 7)); // the 4x3 part at 2,3 is now 8x6 at 4,6
        Assert.Equal(Rgba.Clear, frame.Get(3, 5));
        history.Undo();
        Assert.Equal((2, 3), (data.Sprites.ByName("spr_t")!.Textures[0].Texture!.TargetX, data.Sprites.ByName("spr_t")!.Textures[0].Texture!.TargetY));
    }

    [Fact]
    public void ScalingTrimmedFramesWithPaintLayersKeepsTheLayersForUndo()
    {
        using var data = Trimmed();
        var history = new EditHistory(data);
        // the layers cover the frame as it is drawn: the trimmed part on the sprite's canvas, and an empty layer above it
        var stack = new LayerSet([new PaintLayer("Layer 1", FramePicture.ReadFull(data, "spr_t", 0)), new PaintLayer("Layer 2", new PixelBuffer(16, 16))]);
        var store = LayerStore.Of(data);
        store.Set("spr_t", 0, stack);
        Assert.Equal(2, store.Read(data, "spr_t", 0).Layers.Count);

        history.Execute(SpriteResize.Build(data, "spr_t", 0, new ResizeSpec(true, 32, 32), true, null));
        var item = data.Sprites.ByName("spr_t")!.Textures[0].Texture!;
        Assert.Equal((0, 0, 32, 32), (item.TargetX, item.TargetY, item.TargetWidth, item.TargetHeight));
        Assert.Single(store.Read(data, "spr_t", 0).Layers);

        // another edit after the resize flattens nothing more, and undoing both brings the layers back
        history.Execute(new ImageEditCommand("spr_t", 0, null, [new ImageOp(ImageOps.Stroke, "1", "0", "#00FF00", "1,1 5,1")]));
        history.Undo();
        history.Undo();
        Assert.Equal(2, store.Read(data, "spr_t", 0).Layers.Count);
    }

    [Fact]
    public void AnEditImageRecordFromBeforeTheDrawnFramesReplaysOnTheStoredPart()
    {
        using var data = Trimmed();
        // a 1.1.0 journal record has no "drawn" mark: its stroke at 0,0 meant the corner of the stored part at 2,3
        var args = new ImageEditCommand("spr_t", 0, null, [new ImageOp(ImageOps.Stroke, "1", "0", "#00FF00", "0,0 0,0")]).Args.Where(p => p.Key != "drawn").ToDictionary();
        new EditHistory(data).Execute(EditCommand.Create(ImageEditCommand.Name, args));
        var item = data.Sprites.ByName("spr_t")!.Textures[0].Texture!;
        Assert.Equal((2, 3), (item.TargetX, item.TargetY));
        Assert.Equal(new Rgba(0, 255, 0, 255), FramePicture.ReadFull(data, "spr_t", 0).Get(2, 3));
    }

    [Fact]
    public void PaintLayersKeptForTheStoredPartOfATrimmedFrameMoveOntoTheCanvas()
    {
        using var data = Trimmed();
        // a stack saved by 1.1.0 covers only the stored 4x3 part at 2,3
        var store = LayerStore.Of(data);
        store.Set("spr_t", 0, new LayerSet([new PaintLayer("Layer 1", Solid(4, 3, Red)), new PaintLayer("Layer 2", new PixelBuffer(4, 3))]));
        var read = store.Read(data, "spr_t", 0);
        Assert.Equal((2, 16, 16), (read.Count, read.Width, read.Height));
        Assert.Equal(Red, read.Layers[0].Pixels.Get(2, 3));
        Assert.Equal(default, read.Layers[0].Pixels.Get(0, 0));
    }

    [Fact]
    public void EditImageWorksOnATrimmedFrameAsItIsDrawnAndKeepsItInPlace()
    {
        using var data = Trimmed();
        var history = new EditHistory(data);
        Assert.Equal((16, 16), (new FrameTarget("spr_t", 0).Read(data).Width, new FrameTarget("spr_t", 0).Read(data).Height));
        var before = Drawn(data, "spr_t", 0);

        // a stroke outside the stored part lands where it was drawn, and the red part stays at 2,3
        history.Execute(new ImageEditCommand("spr_t", 0, null, [new ImageOp(ImageOps.Stroke, "1", "0", "#00FF00", "12,12 13,12")]));
        var item = data.Sprites.ByName("spr_t")!.Textures[0].Texture!;
        Assert.Equal((0, 0, 16, 16), (item.TargetX, item.TargetY, item.TargetWidth, item.TargetHeight));
        var after = FramePicture.ReadFull(data, "spr_t", 0);
        Assert.Equal(Red, after.Get(2, 3));
        Assert.Equal(new Rgba(0, 255, 0, 255), after.Get(12, 12));

        history.Undo();
        Assert.Equal(before, Drawn(data, "spr_t", 0));
        Assert.Equal((2, 3), (data.Sprites.ByName("spr_t")!.Textures[0].Texture!.TargetX, data.Sprites.ByName("spr_t")!.Textures[0].Texture!.TargetY));
    }

    [Fact]
    public void ANewFrameAndTheGifUseTheWholeSpriteNotTheOffsetOfATrimmedFrame()
    {
        using var data = Trimmed();
        new EditHistory(data).Execute(FrameListCommand.AddBlank(data.Sprites.ByName("spr_t")!, 0));
        var added = data.Sprites.ByName("spr_t")!.Textures[1].Texture!;
        Assert.Equal((0, 0, 16, 16), (added.TargetX, added.TargetY, added.TargetWidth, added.TargetHeight));

        var gif = SheetSplit.Read(SpriteGif.ToGif(data, "spr_t"));
        Assert.All(gif, f => Assert.Equal((16, 16), (f.Width, f.Height)));
        Assert.Equal(Red, gif[0].Get(2, 3));
    }

    [Fact]
    public void AFrameOffsetSurvivesTheJournal()
    {
        using var data = Trimmed();
        var command = new FrameOwnPictureCommand("spr_t", 0, FramePicture.ToPng(Solid(2, 2, Red)), (6, 4));
        var replayed = FrameOwnPictureCommand.FromArgs(command.Args);
        new EditHistory(data).Execute(replayed);
        var item = data.Sprites.ByName("spr_t")!.Textures[0].Texture!;
        Assert.Equal((6, 4), (item.TargetX, item.TargetY));
    }

    [Fact]
    public void AQuotedRunnerPathIsFound()
    {
        using var dir = new TempDir();
        var exe = dir.File("runner.exe");
        File.WriteAllText(exe, "");
        Assert.Equal(exe, RunLocator.Resolve($"\"{exe}\""));
        var dataFile = dir.File("data.win");
        Assert.NotEqual(RunnerCheck.Missing, RunLocator.Check($"\"{exe}\"", dataFile, null));
        Assert.Equal(RunLocator.Check(exe, dataFile, null), RunLocator.Check($"\"{exe}\"", dataFile, null));
    }

    [Fact]
    public void AFolderPickedWithASeparatorAtTheEndStillHoldsItsFiles()
    {
        var folder = Path.Combine(Path.GetTempPath(), "spr_x");
        Assert.Equal(Path.Combine(folder, "spr_x_0.png"), CopyPackage.PathInside(folder + Path.DirectorySeparatorChar, "spr_x_0.png"));
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        Assert.Equal(Path.Combine(root, "a.png"), CopyPackage.PathInside(root, "a.png"));
    }

    private static (int, int) Size(string png)
    {
        var picture = FramePicture.FromBytes(File.ReadAllBytes(png));
        return (picture.Width, picture.Height);
    }
}
