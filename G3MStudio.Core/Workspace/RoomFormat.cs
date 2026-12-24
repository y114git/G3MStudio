using G3MLib.DataFile;
using G3MLib.DataFile.Models;

namespace G3MStudio.Core.Workspace;

/// <summary>What the runner expects of a room beyond its contents, by the GameMaker version of the game.</summary>
public static class RoomFormat
{
    private const GameMakerRoom.RoomEntryFlags VersionFlags = GameMakerRoom.RoomEntryFlags.IsGMS2 | GameMakerRoom.RoomEntryFlags.IsGMS2_3 | GameMakerRoom.RoomEntryFlags.IsGM2024_13;

    /// <summary>
    /// Gives a new room the shape of the game's other rooms. A game with layers stops at a room that has the eight backgrounds of the older layout ("Background found"),
    /// and runs no Create event in a room without the flags of its version.
    /// </summary>
    public static void Fit(GameMakerData data, GameMakerRoom room)
    {
        if (!data.IsGameMaker2()) return;
        room.Backgrounds.Clear();
        var others = data.Rooms.Where(r => r is not null && r != room).Select(r => r.Flags & VersionFlags).FirstOrDefault(f => f != 0);
        room.Flags |= others != 0 ? others : GameMakerRoom.RoomEntryFlags.IsGMS2
            | (data.IsVersionAtLeast(2, 3) ? GameMakerRoom.RoomEntryFlags.IsGMS2_3 : 0)
            | (data.IsVersionAtLeast(2024, 13) ? GameMakerRoom.RoomEntryFlags.IsGM2024_13 : 0);
    }

    /// <summary>Makes the rooms of an empty new game ones it can start in, and puts them in the room order.</summary>
    public static void FitNewGame(GameMakerData data)
    {
        foreach (var room in data.Rooms)
        {
            Fit(data, room);
            if (data.GeneralInfo.RoomOrder.All(r => r.Resource != room)) data.GeneralInfo.RoomOrder.Add(new GameMakerResourceById<GameMakerRoom, GameMakerChunkROOM>(room));
        }
    }

    /// <summary>
    /// The creation order of a room by instance id. Since 2024.13 the first room of the game goes by a list of ids of its own: an instance missing there never runs its Create event,
    /// so the missing ones follow at the end. Every other room goes by its master instance list.
    /// </summary>
    public static IReadOnlyList<uint> CreationOrder(GameMakerData data, GameMakerRoom room)
    {
        List<uint> placed = [.. (room.GameObjects ?? []).Where(i => i is not null).Select(i => i.InstanceID)];
        return GoesByIds(data, room) ? [.. (room.InstanceCreationOrderIDs?.InstanceIDs ?? []).Intersect(placed).Union(placed)] : placed;
    }

    internal static bool GoesByIds(GameMakerData data, GameMakerRoom room) => data.IsVersionAtLeast(2024, 13) && data.GeneralInfo?.RoomOrder?.FirstOrDefault()?.Resource == room;

    /// <summary>
    /// Brings the id list of the first room in line with its instances after an edit. Returns the room and its list from before, or null when the list was right or is not used.
    /// </summary>
    internal static (GameMakerRoom Room, GameMakerRoom.InstanceIDList? Before)? ListFirstInstances(GameMakerData data)
    {
        if (data.GeneralInfo?.RoomOrder?.FirstOrDefault()?.Resource is not { } room || !GoesByIds(data, room)) return null;
        var before = room.InstanceCreationOrderIDs;
        var wanted = CreationOrder(data, room);
        if (wanted.SequenceEqual(before?.InstanceIDs ?? [])) return null;
        room.InstanceCreationOrderIDs = new() { InstanceIDs = [.. wanted] };
        return (room, before);
    }
}
