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
}
