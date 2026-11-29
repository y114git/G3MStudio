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
    public async Task ASoundKeptInAnAudioGroupFileCountsWhenThePathIsGiven()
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
        Assert.DoesNotContain(DataDiff.Compare(left, right, Token).Items, i => i.Type == "sounds");
        Assert.Equal(["sounds:snd_ext"], DataDiff.Compare(left, right, a, b, Token).Items.Select(i => i.Key));
    }

    [Fact]
    public void AParticleEmitterCounts() =>
        Assert.Equal(["particleSystems:ps_a"], Changed((_, h) => h.Execute(new SetPropertyCommand("particleSystems", "ps_a", "Emitters[0].Resource.EmitCount", "7"))));
}
