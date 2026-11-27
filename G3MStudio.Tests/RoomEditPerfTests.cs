using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MStudio.Core.Workspace;
using static G3MLib.DataFile.Models.GameMakerRoom;

#pragma warning disable CA2000 // model objects owned by the data model of the test

namespace G3MStudio.Tests;

/// <summary>
/// Edit latency of the room editor. The generated room runs always, with generous budgets (a rebuild of the whole picture per edit would blow them);
/// the real-file profile only runs with G3MSTUDIO_PERF set and prints milliseconds per operation of the biggest rooms of G3MSTUDIO_PERF_FILES.
/// </summary>
public sealed class RoomEditPerfTests(ITestOutputHelper output)
{
    /// <summary>A room of columns x rows tiles and a given number of instances with a sprite, plus a second instance layer and a background.</summary>
    internal static GameMakerRoom BigRoom(GameMakerData data, string name, int instances, int columns, int rows)
    {
        var sprite = RoomRenderTests.Sprite(RoomRenderTests.Picture(data, ImageMagick.MagickColors.Blue, 16));
        var definition = data.GameObjects[0];
        definition.Sprite = sprite;
        var room = new GameMakerRoom { Name = data.Strings.MakeString(name, out _), Width = (uint)(columns * 16), Height = (uint)(rows * 16), Layers = [] };
        var objects = new Layer { LayerName = data.Strings.MakeString("Instances", out _), LayerType = LayerType.Instances, LayerId = 1, LayerDepth = 0, IsVisible = true, ParentRoom = room, Data = new Layer.LayerInstancesData { Instances = [] } };
        for (var i = 0; i < instances; i++)
        {
            var instance = new GameObject { InstanceID = (uint)(100001 + i), X = i % columns * 16, Y = i / columns % rows * 16, ScaleX = 1, ScaleY = 1, ObjectDefinition = definition };
            objects.InstancesData.Instances.Add(instance);
            room.GameObjects.Add(instance);
        }

        var tileSet = new GameMakerBackground { Name = data.Strings.MakeString("ts", out _), Texture = RoomRenderTests.Picture(data, ImageMagick.MagickColors.Red, 64), GMS2TileWidth = 16, GMS2TileHeight = 16, GMS2TileColumns = 4, GMS2TileCount = 16 };
        data.Backgrounds.Add(tileSet);
        var tiles = new Layer { LayerName = data.Strings.MakeString("Tiles", out _), LayerType = LayerType.Tiles, LayerId = 2, LayerDepth = 100, IsVisible = true, ParentRoom = room };
        tiles.Data = new Layer.LayerTilesData { ParentLayer = tiles, Background = tileSet, TilesX = (uint)columns, TilesY = (uint)rows, TileData = [.. Enumerable.Range(0, rows).Select(y => Enumerable.Range(0, columns).Select(x => (uint)((x + y) % 15 + 1)).ToArray())] };
        room.Layers.Add(objects);
        room.Layers.Add(tiles);
        data.Rooms.Add(room);
        return room;
    }

    private static async Task<Workspace> Open(TempDir dir)
    {
        var userData = new UserData(dir.File("user"));
        return await new WorkspaceService(userData, RecentFiles.Load(userData)).OpenAsync(TestData.WriteSample(dir, objects: 2), cancellationToken: TestContext.Current.CancellationToken);
    }

    // Budgets in ms for the edit call of one operation (see RoomEditProbe.Time): the UI thread work on 5000 instances and 40000 tiles. The patched edits take 1 to 15 ms here;
    // building the room again after an edit takes about 100 ms, so these catch that. Generous on purpose.
    private static readonly (string Label, double Budget)[] Budgets =
    [
        ("move one instance", 60), ("move 50 instances", 60), ("rescale one", 60), ("rotate one", 60), ("flip one", 60), ("delete one", 60), ("add one", 60),
        ("undo", 60), ("redo", 60), ("paint 20 tiles", 60), ("erase 20 tiles", 60), ("layer depth", 60), ("layer visibility", 80),
    ];

    [Fact]
    public async Task EditsOnABigGeneratedRoomStayInsideTheirBudgets()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir);
        var room = BigRoom(workspace.Data, "rm_big", 5000, 200, 200);
        var results = await RoomEditProbe.Profile(workspace, room, output.WriteLine);
        foreach (var (label, budget) in Budgets) Budget.AssertUnder(results[label + " [edit call]"], budget, label, output);
        Budget.AssertUnder(results["hit test"], 5, "hit test", output);
        Budget.AssertUnder(results["open room (first build)"], 3000, "open room", output);
    }

    [Fact]
    public async Task AnInstanceEditPatchesTheDrawListToTheSameResultAsBuildingTheRoomAgain()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir);
        var room = BigRoom(workspace.Data, "rm_patch", 300, 30, 20);
        var name = room.Name.Content!;
        var ids = room.GameObjects.Select(i => i.InstanceID).ToList();
        await HeadlessApp.Run(async () =>
        {
            using var textures = new Rooms.TextureBitmaps();
            var preview = new Editor.RoomPreview(room, textures, workspace);
            await preview.Ready;
            var built = preview.View.Scene;
            async Task Same()
            {
                Assert.True(preview.Ready.IsCompleted);
                var fresh = await Rooms.RoomScene.BuildAsync(room, textures);
                var shown = preview.View.Scene!;
                Assert.Equal(fresh.Items.Count, shown.Items.Count);
                for (var i = 0; i < fresh.Items.Count; i++)
                    Assert.Equal((fresh.Items[i].Dest, fresh.Items[i].Source, fresh.Items[i].Flags, fresh.Items[i].Rotation, fresh.Items[i].Element), (shown.Items[i].Dest, shown.Items[i].Source, shown.Items[i].Flags, shown.Items[i].Rotation, shown.Items[i].Element));
            }

            workspace.Edit(new RoomInstanceCommand(name, RoomInstanceCommand.Move, ids[5], 77, 91));
            Assert.Same(built, preview.View.Scene); // patched in place, not built again
            await Same();
            workspace.Edit(new GroupCommand([
                new RoomInstanceCommand(name, RoomInstanceCommand.Set, ids[6], objectName: "rotation") { Value = "30" },
                new RoomInstanceCommand(name, RoomInstanceCommand.Set, ids[6], objectName: "scalex") { Value = "2.5" },
                new RoomInstanceCommand(name, RoomInstanceCommand.FlipX, ids[7])]));
            Assert.Same(built, preview.View.Scene);
            await Same();
            workspace.Undo();
            Assert.Same(built, preview.View.Scene);
            await Same();
            workspace.Redo();
            await Same();
            workspace.Edit(new RoomInstanceCommand(name, RoomInstanceCommand.Delete, ids[8]));
            Assert.Same(built, preview.View.Scene);
            Assert.Equal(299, preview.View.Scene!.Items.Count(i => i.Element is GameObject));
            await Same();
            workspace.Undo(); // the instance comes back at its place in its layer
            Assert.Same(built, preview.View.Scene);
            await Same();
            var added = new RoomInstanceCommand(name, RoomInstanceCommand.Add, 0, 40, 40, workspace.Data.GameObjects[0].Name.Content!);
            workspace.Edit(added);
            Assert.Same(built, preview.View.Scene);
            Assert.Equal(301, preview.View.Scene!.Items.Count(i => i.Element is GameObject));
            await Same();
            workspace.Undo();
            Assert.Same(built, preview.View.Scene);
            await Same();

            var tiles = room.Layers.Single(l => l.TilesData is not null);
            workspace.Edit(new RoomTilesCommand(name, tiles.LayerId, [(1, 2, 9u), (5, 2, 0u), (7, 4, 3u)]));
            Assert.Same(built, preview.View.Scene);
            await Same();
            workspace.Edit(new RoomTilesCommand(name, tiles.LayerId, [(1, 2, 0u), (2, 2, 0u)]));
            Assert.Same(built, preview.View.Scene);
            await Same();
            workspace.Undo();
            await Same();

            workspace.Edit(new RoomLayerCommand(name, RoomLayerCommand.Visible, tiles.LayerId, "0"));
            Assert.Same(built, preview.View.Scene);
            await Same();
            workspace.Undo();
            Assert.Same(built, preview.View.Scene);
            await Same();
            var objects = room.Layers.Single(l => l.InstancesData is not null);
            workspace.Edit(new RoomLayerCommand(name, RoomLayerCommand.Depth, objects.LayerId, "500")); // now behind the tiles
            Assert.Same(built, preview.View.Scene);
            await Same();
            workspace.Edit(new RoomLayerCommand(name, RoomLayerCommand.Visible, objects.LayerId, "0"));
            await Same();
            workspace.Undo();
            await Same();
            workspace.Undo();
            await Same();
        });
    }

    [Fact]
    public async Task ProfileTheBiggestRoomsOfRealFiles()
    {
        if (!Perf.On) return;
        foreach (var file in Perf.Files)
        {
            var userData = new UserData(Path.Combine(Path.GetTempPath(), "g3mperf-" + Guid.NewGuid().ToString("N")));
            using var workspace = await new WorkspaceService(userData, RecentFiles.Load(userData)).OpenAsync(file, cancellationToken: TestContext.Current.CancellationToken);
            var rooms = workspace.Data.Rooms.OrderByDescending(Weight).Take(Environment.GetEnvironmentVariable("G3MSTUDIO_PERF_ROOMS") is { Length: > 0 } n ? int.Parse(n, System.Globalization.CultureInfo.InvariantCulture) : 1);
            foreach (var room in rooms)
            {
                output.WriteLine($"{Path.GetFileName(Path.GetDirectoryName(file))} {room.Name.Content}: {Weight(room):N0} elements, {room.Layers?.Count} layers, {room.Width}x{room.Height}");
                await RoomEditProbe.Profile(workspace, room, output.WriteLine);
            }
        }
    }

    private static int Weight(GameMakerRoom room) =>
        RoomInstanceCommand.Lists(room).Sum(l => l.Count) + (room.Layers?.Sum(l => l.TilesData?.TileData?.Sum(r => r.Count(t => t != 0)) ?? 0) ?? 0);
}
