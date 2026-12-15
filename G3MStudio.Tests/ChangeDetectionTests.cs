using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MStudio.Core.ModPack;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

/// <summary>What the library hash lets the diff see: changes the old property and picture hash missed. The data is generated.</summary>
public sealed class ChangeDetectionTests
{
    private static readonly CancellationToken Token = TestContext.Current.CancellationToken;

    private static GameMakerData Fixture(Action<GameMakerData, EditHistory>? change = null)
    {
        var data = CopyResourcesTests.Source();
        var history = new EditHistory(data);
        history.Execute(ResourceTemplates.New(data, "rooms", "room_a"));
        history.Execute(new RoomLayerCommand("room_a", RoomLayerCommand.AddInstances, 0, "Instances"));
#pragma warning disable CA2000 // the data model owns what is added to it
        var tiles = new GameMakerTexturePageItem { TexturePage = data.EmbeddedTextures[0], SourceX = 32, SourceY = 32, SourceWidth = 32, SourceHeight = 32, TargetWidth = 32, TargetHeight = 32, BoundingWidth = 32, BoundingHeight = 32 };
        data.TexturePageItems.Add(tiles);
        data.Backgrounds.Add(new GameMakerBackground { Name = data.Strings.MakeString("ts_a"), Texture = tiles, GMS2TileWidth = 16, GMS2TileHeight = 16, GMS2TileColumns = 2, GMS2TileCount = 4 });
        var emitter = new GameMakerParticleSystemEmitter { Name = data.Strings.MakeString("pe_a") };
        data.ParticleSystemEmitters.Add(emitter);
        var system = new GameMakerParticleSystem { Name = data.Strings.MakeString("ps_a") };
        system.Emitters.Add(new GameMakerResourceById<GameMakerParticleSystemEmitter, GameMakerChunkPSEM>(emitter));
        data.ParticleSystems.Add(system);
#pragma warning restore CA2000
        history.Execute(new RoomLayerCommand("room_a", RoomLayerCommand.AddTiles, 0, "Tiles", 0, "ts_a"));
#pragma warning disable CA2000 // the data model owns what is added to it
        data.Sounds.Add(new GameMakerSound { Name = data.Strings.MakeString("snd_a"), AudioFile = new GameMakerEmbeddedAudio { Data = [1, 2, 3, 4] }, AudioID = 0, AudioLength = 1 });
#pragma warning restore CA2000
        change?.Invoke(data, history);
        return data;
    }

    private static IReadOnlyList<string> Changed(Action<GameMakerData, EditHistory> change)
    {
        using var left = Fixture();
        using var right = Fixture(change);
        Assert.Empty(DataDiff.Compare(left, left, Token).Items);
        return [.. DataDiff.Compare(left, right, Token).Items.Where(i => i.Type != "code").Select(i => i.Key)];
    }

    [Fact]
    public void ARoomLayerChangeCounts() =>
        Assert.Equal(["rooms:room_a"], Changed((_, h) => h.Execute(new RoomLayerCommand("room_a", RoomLayerCommand.AddInstances, 0, "More"))));

    [Fact]
    public void ASoundsAudioBytesCount() =>
        Assert.Equal(["sounds:snd_a"], Changed((d, _) => d.Sounds.Single(s => s.Name.Content == "snd_a").AudioFile!.Data = [1, 2, 3, 5]));

    [Fact]
    public void AnObjectEventCounts() =>
        Assert.Equal(["objects:obj_a"], Changed((_, h) => h.Execute(new ObjectEventCommand("obj_a", ObjectEventCommand.Add, 3, 0))));

    [Fact]
    public void ARoomTileLayerCellCounts() =>
        Assert.Equal(["rooms:room_a"], Changed((d, h) => h.Execute(new RoomTilesCommand("room_a", d.Rooms.Single(r => r.Name.Content == "room_a").Layers.Single(l => l.LayerName.Content == "Tiles").LayerId, [(0, 0, 1u)]))));

    [Fact]
    public void ATileSetPictureCounts() =>
        Assert.Equal(["tileSets:ts_a"], Changed((d, _) =>
        {
            var item = d.Backgrounds.Single(b => b.Name.Content == "ts_a").Texture;
            var picture = PagePixels.Read(item.TexturePage, item.SourceX, item.SourceY, 1, 1);
            picture.Set(0, 0, new Rgba(255, 0, 0, 255));
            PagePixels.Write(item.TexturePage, [(item.SourceX, item.SourceY, picture)]);
        }));

    // The same pixels at another place on the page: a repack, not a change.
    private static void MoveTexture(GameMakerTexturePageItem item)
    {
        var picture = PagePixels.Read(item.TexturePage, item.SourceX, item.SourceY, item.SourceWidth, item.SourceHeight);
        item.SourceX = 96;
        item.SourceY = 96;
        PagePixels.Write(item.TexturePage, [(item.SourceX, item.SourceY, picture)]);
    }

    [Fact]
    public void ATileSetPictureMovedOnItsPageIsNotAChange() =>
        Assert.Empty(Changed((d, _) => MoveTexture(d.Backgrounds.Single(b => b.Name.Content == "ts_a").Texture)));

    [Fact]
    public void AFontPictureMovedOnItsPageIsNotAChange()
    {
        static void AddFont(GameMakerData d)
        {
#pragma warning disable CA2000 // the data model owns what is added to it
            var item = new GameMakerTexturePageItem { TexturePage = d.EmbeddedTextures[0], SourceX = 32, SourceY = 32, SourceWidth = 16, SourceHeight = 16, TargetWidth = 16, TargetHeight = 16, BoundingWidth = 16, BoundingHeight = 16 };
            d.TexturePageItems.Add(item);
            d.Fonts.Add(new GameMakerFont { Name = d.Strings.MakeString("fnt_a"), DisplayName = d.Strings.MakeString("Arial"), Texture = item });
#pragma warning restore CA2000
        }

        using var left = Fixture((d, _) => AddFont(d));
        using var right = Fixture((d, _) =>
        {
            AddFont(d);
            MoveTexture(d.Fonts.Single(f => f.Name.Content == "fnt_a").Texture);
        });
        Assert.DoesNotContain(DataDiff.Compare(left, right, Token).Items, i => i.Type == "fonts");
    }

    [Fact]
    public async Task ASoundKeptInAnAudioGroupFileCountsWhenThePathIsGivenAndIsNotComparedWithout()
    {
        using var dir = new TempDir();
        string Make(string name, byte value)
        {
            using var data = TestData.Create(0);
#pragma warning disable CA2000 // the data model owns what is added to it
            data.AudioGroups.Add(new GameMakerAudioGroup { Name = data.Strings.MakeString("audiogroup_default"), Path = data.Strings.MakeString("") });
            data.AudioGroups.Add(new GameMakerAudioGroup { Name = data.Strings.MakeString("ag_music"), Path = data.Strings.MakeString("audiogroup1.dat") });
#pragma warning disable CA2000 // the data model owns what is added to it
            data.Sounds.Add(new GameMakerSound { Name = data.Strings.MakeString("snd_ext"), AudioGroup = data.AudioGroups[1], AudioID = 0, AudioLength = 1 });
#pragma warning restore CA2000
            Directory.CreateDirectory(dir.File(name));
            ExternalAudioTests.WriteGroup(Path.Combine(dir.File(name), "audiogroup1.dat"), [1, 2, 3, value]);
            return TestData.Write(Path.Combine(dir.File(name), "data.win"), data);
        }

        var (a, b) = (Make("a", 4), Make("b", 5));
        using var left = await GameMakerIO.ReadAsync(a, cancellationToken: Token);
        using var right = await GameMakerIO.ReadAsync(b, cancellationToken: Token);
        var blind = Assert.Single(DataDiff.Compare(left, right, Token).Items, i => i.Type == "sounds");
        Assert.Equal((ChangeKind.Unchecked, new UnreadContent(Fingerprinter.Audio, true, true)), (blind.Kind, blind.Unread));
        Assert.Equal(["sounds:snd_ext"], DataDiff.Compare(left, right, a, b, Token).Items.Select(i => i.Key));
    }

    // A data file in its own folder with sounds in audiogroup1.dat; with no entries the group file is not written beside it.
    private static string WithGroup(TempDir dir, string name, byte[][]? entries, float volume, params (string Sound, int Id)[] sounds)
    {
        using var data = TestData.Create(0);
#pragma warning disable CA2000 // the data model owns what is added to it
        data.AudioGroups.Add(new GameMakerAudioGroup { Name = data.Strings.MakeString("audiogroup_default"), Path = data.Strings.MakeString("") });
        data.AudioGroups.Add(new GameMakerAudioGroup { Name = data.Strings.MakeString("ag_music"), Path = data.Strings.MakeString("audiogroup1.dat") });
        foreach (var (sound, id) in sounds) data.Sounds.Add(new GameMakerSound { Name = data.Strings.MakeString(sound), AudioGroup = data.AudioGroups[1], AudioID = id, AudioLength = 1, Volume = volume });
#pragma warning restore CA2000
        Directory.CreateDirectory(dir.File(name));
        if (entries is not null) ExternalAudioTests.WriteGroup(Path.Combine(dir.File(name), "audiogroup1.dat"), entries);
        return TestData.Write(Path.Combine(dir.File(name), "data.win"), data);
    }

    private static async Task<IReadOnlyList<DiffItem>> CompareFiles(string a, string b)
    {
        using var left = await GameMakerIO.ReadAsync(a, cancellationToken: Token);
        using var right = await GameMakerIO.ReadAsync(b, cancellationToken: Token);
        return DataDiff.Compare(left, right, a, b, Token).Items;
    }

    [Fact]
    public async Task ASoundWhoseAudioGroupFileIsMissingOnOneSideIsNotComparedUnlessTheRestDiffers()
    {
        using var dir = new TempDir();
        var full = WithGroup(dir, "full", [[1, 2, 3, 4]], 1, ("snd_ext", 0));
        var item = Assert.Single(await CompareFiles(full, WithGroup(dir, "bare", null, 1, ("snd_ext", 0))));
        Assert.Equal((ChangeKind.Unchecked, new UnreadContent(Fingerprinter.Audio, false, true)), (item.Kind, item.Unread));
        item = Assert.Single(await CompareFiles(full, WithGroup(dir, "quieter", null, 0.5f, ("snd_ext", 0))));
        Assert.Equal((ChangeKind.Changed, new UnreadContent(Fingerprinter.Audio, false, true)), (item.Kind, item.Unread));
    }

    [Fact]
    public async Task ASoundWhoseAudioGroupEntryWasRenumberedIsNotAChange()
    {
        using var dir = new TempDir();
        var before = WithGroup(dir, "before", [[9], [1, 2, 3, 4]], 1, ("snd_x", 0), ("snd_ext", 1));
        var after = WithGroup(dir, "after", [[1, 2, 3, 4]], 1, ("snd_ext", 0));
        Assert.Equal([("sounds:snd_x", ChangeKind.Removed)], (await CompareFiles(before, after)).Select(i => (i.Key, i.Kind)));
        var other = WithGroup(dir, "other", [[1, 2, 3, 5]], 1, ("snd_ext", 0));
        Assert.Equal([("sounds:snd_ext", ChangeKind.Changed)], (await CompareFiles(after, other)).Select(i => (i.Key, i.Kind)));
    }

    // The frames of spr_a on a page kept outside the data file whose file is not there.
    internal static void OnMissingPage(GameMakerData data, EditHistory? history = null)
    {
#pragma warning disable CA2000 // the data model owns what is added to it
        var page = new GameMakerEmbeddedTexture { TextureExternal = true, TextureData = null! }; // no picture: it is read from a file that is not there
#pragma warning restore CA2000
        data.EmbeddedTextures.Add(page);
        foreach (var frame in Fingerprinter.Textures(data.Sprites.First(s => s.Name.Content == "spr_a"))) frame.TexturePage = page;
    }

    [Fact]
    public void ASpriteOnAMissingPageIsNeverCalledUnchanged()
    {
        using var plain = Fixture();
        using var outside = Fixture(OnMissingPage);
        using var moved = Fixture((d, h) =>
        {
            OnMissingPage(d);
            h.Execute(new SetPropertyCommand("sprites", "spr_a", "OriginX", "3"));
        });
        var self = Assert.Single(DataDiff.Compare(outside, outside, Token).Items);
        Assert.Equal(("sprites:spr_a", ChangeKind.Unchecked, new UnreadContent(Fingerprinter.Pictures, true, true)), (self.Key, self.Kind, self.Unread));
        var item = Assert.Single(DataDiff.Compare(plain, outside, Token).Items, i => i.Type == "sprites");
        Assert.Equal((ChangeKind.Unchecked, new UnreadContent(Fingerprinter.Pictures, false, true)), (item.Kind, item.Unread));
        Assert.Equal(ChangeKind.Changed, Assert.Single(DataDiff.Compare(plain, moved, Token).Items, i => i.Type == "sprites").Kind);
    }

    // spr_a with a second frame on a missing page; with red, its first frame sits on a red page of the same size instead of the clear one.
    private static void TwoFrames(GameMakerData data, bool red)
    {
        OnMissingPage(data);
        var sprite = data.Sprites.First(s => s.Name.Content == "spr_a");
        var first = Fingerprinter.Textures(sprite).First();
#pragma warning disable CA2000 // the data model owns what is added to it
        first.TexturePage = data.EmbeddedTextures[0];
        if (red)
        {
            using var canvas = new ImageMagick.MagickImage(ImageMagick.MagickColors.Red, 128, 128);
            first.TexturePage = new GameMakerEmbeddedTexture { TextureData = new GameMakerEmbeddedTexture.TexData { Image = G3MLib.DataFile.Util.GMImage.FromMagickImage(canvas).ConvertToPng() } };
            data.EmbeddedTextures.Add(first.TexturePage);
        }

        var second = new GameMakerTexturePageItem { TexturePage = data.EmbeddedTextures.First(t => t.TextureExternal), SourceWidth = first.SourceWidth, SourceHeight = first.SourceHeight, TargetWidth = first.TargetWidth, TargetHeight = first.TargetHeight, BoundingWidth = first.BoundingWidth, BoundingHeight = first.BoundingHeight };
        data.TexturePageItems.Add(second);
        sprite.Textures.Add(new GameMakerSprite.TextureEntry { Texture = second });
#pragma warning restore CA2000
    }

    [Fact]
    public void AFrameBothFilesCanReadCountsWhenAnotherFrameCannotBeRead()
    {
        using var clear = Fixture((d, _) => TwoFrames(d, false));
        using var red = Fixture((d, _) => TwoFrames(d, true));
        Assert.Equal(ChangeKind.Unchecked, Assert.Single(DataDiff.Compare(clear, clear, Token).Items).Kind);
        var item = Assert.Single(DataDiff.Compare(clear, red, Token).Items, i => i.Type == "sprites");
        Assert.Equal((ChangeKind.Changed, new UnreadContent(Fingerprinter.Pictures, true, true)), (item.Kind, item.Unread));
    }

    [Fact]
    public async Task ASoundStreamedFromOutsideItsFolderIsNotCalledUnchanged()
    {
        using var dir = new TempDir();
        using (var data = TestData.Create(0))
        {
#pragma warning disable CA2000 // the data model owns what is added to it
            data.Sounds.Add(new GameMakerSound { Name = data.Strings.MakeString("snd_out"), File = data.Strings.MakeString("../outside.ogg"), AudioID = -1 });
#pragma warning restore CA2000
            Directory.CreateDirectory(dir.File("game"));
            TestData.Write(Path.Combine(dir.File("game"), "data.win"), data);
        }

        var path = Path.Combine(dir.File("game"), "data.win");
        var item = Assert.Single(await CompareFiles(path, path));
        Assert.Equal((ChangeKind.Unchecked, new UnreadContent(Fingerprinter.Audio, true, true)), (item.Kind, item.Unread));
    }

    [Fact]
    public void AParticleEmitterCounts() =>
        Assert.Equal(["particleSystems:ps_a"], Changed((_, h) => h.Execute(new SetPropertyCommand("particleSystems", "ps_a", "Emitters[0].Resource.EmitCount", "7"))));
}
