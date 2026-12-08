using System.Text.Json.Nodes;
using G3MLib.DataFile;
using G3MStudio.Core.Workspace;
using ImageMagick;

namespace G3MStudio.Tests;

public sealed class ResourceImportTests
{
    private static ImportBuild BuildAll(GameMakerData data, ImportScan scan, ImportParts parts = ImportParts.All) =>
        ResourceImport.Build(data, scan.Items.Select(i => (i, ResourceImport.DefaultAction(data, i))), parts, scan.Emitters);

    private static void Picture(string path, int width, int height, MagickColor? color = null)
    {
        using var image = new MagickImage(color ?? MagickColors.Red, (uint)width, (uint)height);
        image.Write(path, MagickFormat.Png);
    }

    // A data file with spr_a (one 16x16 frame of the template), exported to a folder in the export layout.
    private static async Task<(Workspace Workspace, string Folder)> Exported(TempDir dir)
    {
        using (var source = CopyResourcesTests.Source()) TestData.Write(dir.File("a.win"), source);
        var userData = new UserData(dir.File("user"));
        var workspace = await new WorkspaceService(userData, RecentFiles.Load(userData)).OpenAsync(dir.File("a.win"), cancellationToken: TestContext.Current.CancellationToken);
        var folder = dir.File("export");
        await ResourceTransfer.ExportAllAsync(workspace, folder, null, TestContext.Current.CancellationToken);
        return (workspace, folder);
    }

    [Fact]
    public void LooseFilesBecomeASpriteASoundAndAScriptInOneUndoableStep()
    {
        using var dir = new TempDir();
        using var data = TestData.Create(1, true);
        TestData.AddPage(data);
        Picture(dir.File("hero one.png"), 40, 24);
        File.WriteAllBytes(dir.File("beep.wav"), WavEdit.Silence(1));
        File.WriteAllText(dir.File("scr_new.gml"), "return 7;");
        File.WriteAllText(dir.File("obj_0.gml"), "return 8;");
        File.WriteAllText(dir.File("notes.txt"), "x");

        var scan = ResourceImport.Scan(data, [dir.Path]);
        Assert.Contains(scan.Items, i => i is { Type: "sprites", Name: "hero_one", Frames: (1, 40, 24) });
        Assert.Contains(scan.Items, i => i is { Type: "sounds", Name: "beep" });
        Assert.Contains(scan.Items, i => i is { Type: "scripts", Name: "scr_new", Refusal: null });
        Assert.NotNull(Assert.Single(scan.Items, i => i.Name == "obj_0").Refusal); // an object has the name
        Assert.Single(scan.Ignored, i => i.StartsWith("notes.txt", StringComparison.Ordinal));

        var history = new EditHistory(data);
        history.Execute(BuildAll(data, scan).Command!);
        Assert.Equal((40, 24), ((int)data.Sprites.ByName("hero_one")!.Width, (int)data.Sprites.ByName("hero_one")!.Height));
        Assert.NotNull(data.Sounds.ByName("beep"));
        Assert.Contains(data.Code, c => c.Name.Content == "gml_Script_scr_new");

        history.Undo();
        Assert.Null(data.Sprites.ByName("hero_one"));
        Assert.Null(data.Sounds.ByName("beep"));
        Assert.DoesNotContain(data.Scripts, s => s.Name.Content == "scr_new");
        Assert.False(history.CanUndo);

        File.WriteAllText(dir.File("bad.wav"), "not audio");
        var bad = ResourceImport.Scan(data, [dir.File("bad.wav")]);
        Assert.Throws<InvalidDataException>(() => BuildAll(data, bad));
    }

    [Fact]
    public void NumberedPicturesAreFramesInNumberOrderAndMixedSizesAreRefused()
    {
        using var dir = new TempDir();
        using var data = TestData.Create(0);
        Picture(dir.File("spr_x_10.png"), 8, 8, MagickColors.Blue);
        Picture(dir.File("spr_x_0.png"), 8, 8);
        Picture(dir.File("spr_x_1.png"), 8, 8);
        Picture(dir.File("spr_y_0.png"), 8, 8);
        Picture(dir.File("spr_y_1.png"), 9, 8);

        var scan = ResourceImport.Scan(data, [dir.Path]);
        var x = Assert.Single(scan.Items, i => i.Name == "spr_x");
        Assert.Equal(["spr_x_0.png", "spr_x_1.png", "spr_x_10.png"], x.Pictures.Select(Path.GetFileName));
        Assert.Null(x.Refusal);
        Assert.Equal(ImportAction.Refused, ResourceImport.DefaultAction(data, Assert.Single(scan.Items, i => i.Name == "spr_y")));
    }

    [Fact]
    public async Task ASpriteTakesOnlyThePartsItsFilesHoldAndUnchangedFramesAreLeftAlone()
    {
        using var dir = new TempDir();
        var (workspace, folder) = await Exported(dir);
        using var _ = workspace;
        var data = workspace.Data;
        var item = Path.Combine(folder, "Sprites", "spr_a");
        var sprite = data.Sprites.ByName("spr_a")!;
        var (width, height) = ((int)sprite.Width, (int)sprite.Height);

        // Untouched export: nothing changes.
        var same = BuildAll(data, ResourceImport.Scan(data, [item]));
        Assert.Null(same.Command);
        Assert.Equal(1, same.Unchanged);

        // Settings only: the origin moves, the frame stays.
        var json = Path.Combine(item, "spr_a.json");
        var node = JsonNode.Parse(await File.ReadAllTextAsync(json, TestContext.Current.CancellationToken))!.AsObject();
        node["originX"] = 5;
        await File.WriteAllTextAsync(json, node.ToJsonString(), TestContext.Current.CancellationToken);
        var frame = FramePicture.Read(data, "spr_a", 0).Data.ToArray();
        workspace.History.Execute(BuildAll(data, ResourceImport.Scan(data, [item]), ImportParts.Properties).Command!);
        Assert.Equal(5, data.Sprites.ByName("spr_a")!.OriginX);
        Assert.Equal(frame, FramePicture.Read(data, "spr_a", 0).Data);

        // Pictures only: two new frames, the origin from the data file stays.
        foreach (var png in Directory.GetFiles(item, "*.png")) File.Delete(png);
        Picture(Path.Combine(item, "spr_a_0.png"), width, height, MagickColors.Green);
        Picture(Path.Combine(item, "spr_a_1.png"), width, height, MagickColors.Blue);
        node["originX"] = 9;
        await File.WriteAllTextAsync(json, node.ToJsonString(), TestContext.Current.CancellationToken);
        workspace.History.Execute(BuildAll(data, ResourceImport.Scan(data, [item]), ImportParts.Pictures).Command!);
        Assert.Equal(2, data.Sprites.ByName("spr_a")!.Textures.Count);
        Assert.Equal(5, data.Sprites.ByName("spr_a")!.OriginX);

        workspace.History.Undo();
        workspace.History.Undo();
        Assert.Single(data.Sprites.ByName("spr_a")!.Textures);
        Assert.Equal(frame, FramePicture.Read(data, "spr_a", 0).Data);
        Assert.NotEqual(5, data.Sprites.ByName("spr_a")!.OriginX);
    }

    [Fact]
    public async Task PicturesOfAnotherSizeMoveTheOriginByTheSizeChoiceOverTheRecordedOne()
    {
        using var dir = new TempDir();
        var (workspace, folder) = await Exported(dir);
        using var _ = workspace;
        var data = workspace.Data;
        var item = Path.Combine(folder, "Sprites", "spr_a");
        var sprite = data.Sprites.ByName("spr_a")!;
        var (width, height, originX, originY) = ((int)sprite.Width, (int)sprite.Height, sprite.OriginX, sprite.OriginY);
        foreach (var png in Directory.GetFiles(item, "*.png")) File.Delete(png);
        Picture(Path.Combine(item, "spr_a_0.png"), width + 8, height + 16, MagickColors.Green);
        var json = Path.Combine(item, "spr_a.json");
        var node = JsonNode.Parse(await File.ReadAllTextAsync(json, TestContext.Current.CancellationToken))!.AsObject();
        (node["width"], node["height"], node["originX"], node["originY"]) = (width + 8, height + 16, 3, 3);
        await File.WriteAllTextAsync(json, node.ToJsonString(), TestContext.Current.CancellationToken);
        var build = BuildAll(data, ResourceImport.Scan(data, [item]));
        Assert.Equal([new SpriteResized("spr_a", width, height, width + 8, height + 16)], build.Resized);
        workspace.History.Execute(build.Command!);
        Assert.Equal((width + 8u, height + 16u, originX + 4, originY + 16), (sprite.Width, sprite.Height, sprite.OriginX, sprite.OriginY)); // bottom center
    }

    [Fact]
    public async Task AWholeExportedFolderGoesBackInAsOneUndoableStep()
    {
        using var dir = new TempDir();
        var (workspace, folder) = await Exported(dir);
        using var _ = workspace;
        var data = workspace.Data;
        workspace.History.Execute(new EditCodeCommand("gml_Script_scr_use", "return 1;"));
        workspace.History.Execute(new ResourceListCommand("objects", ResourceListCommand.Delete, "obj_0"));

        var scan = ResourceImport.Scan(data, [folder]);
        var obj = Assert.Single(scan.Items, i => i.Name == "obj_0");
        Assert.True(ResourceImport.DefaultAction(data, obj) == ImportAction.Add, obj.Refusal);
        var build = BuildAll(data, scan);
        workspace.History.Execute(build.Command!);
        Assert.NotNull(data.GameObjects.ByName("obj_0"));
        Assert.Contains("return 7", CodeText.Decompile(data, "gml_Script_scr_use"), StringComparison.Ordinal);

        workspace.History.Undo();
        Assert.Null(data.GameObjects.ByName("obj_0"));
        Assert.Contains("return 1", CodeText.Decompile(data, "gml_Script_scr_use"), StringComparison.Ordinal);
    }

    [Fact]
    public void AnOggFileMakesACompressedSoundAndAnAudioOnlyFileKeepsTheSettings()
    {
        using var dir = new TempDir();
        using var data = TestData.Create(0);
        File.WriteAllBytes(dir.File("tune.ogg"), AudioCodec.Convert(WavEdit.Silence(1), "ogg"));

        var history = new EditHistory(data);
        history.Execute(BuildAll(data, ResourceImport.Scan(data, [dir.File("tune.ogg")])).Command!);
        var sound = data.Sounds.ByName("tune")!;
        Assert.Equal(".ogg", sound.Type!.Content);
        Assert.True(sound.Flags.HasFlag(G3MLib.DataFile.Models.GameMakerSound.AudioEntryFlags.IsCompressed));
        Assert.Equal("ogg", SoundAudio.Format(sound.AudioFile!.Data));

        sound.Volume = 0.25f;
        File.WriteAllBytes(dir.File("tune.wav"), WavEdit.Silence(2));
        File.Delete(dir.File("tune.ogg"));
        var scan = ResourceImport.Scan(data, [dir.File("tune.wav")]);
        Assert.Equal(ImportAction.Replace, ResourceImport.DefaultAction(data, scan.Items[0]));
        history.Execute(BuildAll(data, scan).Command!);
        Assert.Equal("wav", SoundAudio.Format(data.Sounds.ByName("tune")!.AudioFile!.Data));
        Assert.Equal(0.25f, data.Sounds.ByName("tune")!.Volume);

        history.Undo();
        Assert.Equal("ogg", SoundAudio.Format(data.Sounds.ByName("tune")!.AudioFile!.Data));
    }

    [Fact]
    public async Task ASpriteFromAPictureHasThePictureSizeInAGame()
    {
        var file = Corpus.Files(Corpus.Folder).First();
        using var dir = new TempDir();
        using var data = await GameMakerIO.ReadAsync(file, cancellationToken: TestContext.Current.CancellationToken);
        Picture(dir.File("hero_from_test.png"), 40, 24);
        BuildAll(data, ResourceImport.Scan(data, [dir.File("hero_from_test.png")])).Command!.Apply(data);
        var made = data.Sprites.ByName("hero_from_test")!;
        Assert.Equal((40, 24), ((int)made.Width, (int)made.Height));
        Assert.Equal(24, made.Textures[0].Texture!.TargetHeight);
    }

    [Fact]
    public void UntickedPicturesLeaveANewSpriteOutAndABrokenJsonStopsTheImportCleanly()
    {
        using var dir = new TempDir();
        using var data = TestData.Create(0);
        TestData.AddPage(data);
        Picture(dir.File("spr_new.png"), 8, 8);
        File.WriteAllText(dir.File("spr_new.json"), "{\"originX\": 2}");
        var scan = ResourceImport.Scan(data, [dir.Path]);

        // Settings only: a new sprite cannot be made without its pictures, so it is left out instead of failing the import.
        var settingsOnly = BuildAll(data, scan, ImportParts.Properties);
        Assert.Null(settingsOnly.Command);
        Assert.Equal(ImportParts.None, ResourceImport.PartsTaken(scan.Items[0], ImportAction.Add, ImportParts.Properties));

        // A .json broken before the scan refuses its sprite; one broken after the scan stops the build with nothing changed.
        File.WriteAllText(dir.File("spr_new.json"), "{\"originX\": ");
        Assert.Contains("not valid JSON", Assert.Single(ResourceImport.Scan(data, [dir.Path]).Items).Refusal, StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => BuildAll(data, scan));
        Assert.Null(data.Sprites.ByName("spr_new"));
    }

    [Fact]
    public void ACopyNameSkipsANameThisImportAdds()
    {
        using var dir = new TempDir();
        using var data = TestData.Create(0);
        TestData.AddPage(data);
        var history = new EditHistory(data);
        history.Execute(ResourceTemplates.New(data, "objects", "hero"));
        Picture(dir.File("hero.png"), 8, 8);
        Picture(dir.File("hero_copy.png"), 8, 8, MagickColors.Blue);
        Picture(dir.File("hp_2.png"), 8, 8);
        var scan = ResourceImport.Scan(data, [dir.Path]);
        Assert.Contains(scan.Items, i => i.Name == "hp_2"); // a lone numbered picture keeps its whole name
        Assert.Equal(ImportAction.AddCopy, ResourceImport.DefaultAction(data, Assert.Single(scan.Items, i => i.Name == "hero")));

        var build = BuildAll(data, scan);
        history.Execute(build.Command!);
        Assert.NotNull(data.Sprites.ByName("hero_copy"));
        Assert.NotNull(data.Sprites.ByName("hero_copy2"));
        Assert.Contains("sprites:hero_copy2", build.Keys);
    }

    [Fact]
    public void TwoNewResourcesWithOneNameKeepOnlyTheFirst()
    {
        using var dir = new TempDir();
        using var data = TestData.Create(0);
        TestData.AddPage(data);
        Picture(dir.File("thing.png"), 8, 8);
        File.WriteAllText(dir.File("thing.gml"), "show_debug_message(1);");
        var scan = ResourceImport.Scan(data, [dir.Path]);

        Assert.Single(scan.Items, i => i.Name == "thing" && i.Refusal is null);
        Assert.Single(scan.Items, i => i.Name == "thing" && i.Refusal is not null);
        new EditHistory(data).Execute(BuildAll(data, scan).Command!);
    }

    [Theory]
    [InlineData("export")]
    [InlineData("type")]
    [InlineData("item")]
    [InlineData("json")]
    public async Task AnExportedRoomImportsIntoAnotherDataFileFromEveryLevelOfTheExport(string level)
    {
        using var dir = new TempDir();
        using (var source = CopyResourcesTests.Source())
        {
            var history = new EditHistory(source);
            history.Execute(ResourceTemplates.New(source, "rooms", "rm_export"));
            TestData.Write(dir.File("a.win"), source);
        }

        var userData = new UserData(dir.File("user"));
        using var workspace = await new WorkspaceService(userData, RecentFiles.Load(userData)).OpenAsync(dir.File("a.win"), cancellationToken: TestContext.Current.CancellationToken);
        await ResourceTransfer.ExportAllAsync(workspace, dir.File("export"), null, TestContext.Current.CancellationToken);
        var roomFolder = Directory.GetDirectories(dir.File("export"), "rm_export", SearchOption.AllDirectories).Single();
        // The data folder an export writes, its Rooms folder, the room's folder, or the room's settings file alone.
        var picked = level switch
        {
            "export" => dir.File("export"),
            "type" => Path.GetDirectoryName(roomFolder)!,
            "item" => roomFolder,
            _ => Assert.Single(Directory.GetFiles(roomFolder, "*.json")),
        };

        using var target = TestData.Create(1, false);
        var scan = ResourceImport.Scan(target, [picked]);
        var room = Assert.Single(scan.Items, i => i.Name == "rm_export");
        Assert.True(ResourceImport.DefaultAction(target, room) == ImportAction.Add, room.Refusal);
        new EditHistory(target).Execute(BuildAll(target, scan).Command!);
        Assert.NotNull(target.Rooms.ByName("rm_export"));
    }
}
