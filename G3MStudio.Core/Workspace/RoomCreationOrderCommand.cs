using System.Globalization;
using G3MLib.DataFile;
using G3MLib.DataFile.Models;

namespace G3MStudio.Core.Workspace;

/// <summary>Moves one instance to a position in the room's creation order, see <see cref="RoomFormat.CreationOrder"/>.</summary>
public sealed class RoomCreationOrderCommand : EditCommand
{
    public const string Name = "roomOrder";

    private readonly string _room;
    private readonly uint _id;
    private readonly int _index;
    private List<GameMakerRoom.GameObject>? _oldOrder;
    private GameMakerRoom.InstanceIDList? _oldIds;

    public RoomCreationOrderCommand(string room, uint id, int index) => (_room, _id, _index) = (room, id, index);

    public override string Kind => Name;

    public override string Editor => "rooms";

    public override IReadOnlyDictionary<string, string> Args => new Dictionary<string, string>
    {
        ["room"] = _room,
        ["id"] = _id.ToString(CultureInfo.InvariantCulture),
        ["index"] = _index.ToString(CultureInfo.InvariantCulture),
    };

    public override IReadOnlyList<ProjectTouch>? Touches => [new("Rooms", _room)];

    public static RoomCreationOrderCommand FromArgs(IReadOnlyDictionary<string, string> a) =>
        new(a["room"], uint.Parse(a["id"], CultureInfo.InvariantCulture), int.Parse(a["index"], CultureInfo.InvariantCulture));

    private GameMakerRoom FindRoom(GameMakerData data) =>
        data.Rooms.FirstOrDefault(r => r?.Name?.Content == _room) ?? throw new InvalidOperationException($"Room '{_room}' does not exist.");

    private GameMakerPointerList<GameMakerRoom.GameObject> Order(GameMakerData data) =>
        FindRoom(data).GameObjects ?? throw new InvalidOperationException($"Room '{_room}' has no instance list.");

    private static void Fill(GameMakerPointerList<GameMakerRoom.GameObject> list, List<GameMakerRoom.GameObject> order)
    {
        list.Clear();
        foreach (var instance in order) list.Add(instance);
    }

    public override void Apply(GameMakerData data)
    {
        var list = Order(data);
        var room = FindRoom(data);
        List<GameMakerRoom.GameObject> old = [.. list];
        var order = old.ToList();
        if (RoomFormat.GoesByIds(data, room))
        {
            var places = RoomFormat.CreationOrder(data, room).Distinct().Select((id, place) => (id, place)).ToDictionary(p => p.id, p => p.place);
            order = [.. old.OrderBy(i => i is null ? int.MaxValue : places[i.InstanceID])];
        }

        var from = order.FindIndex(i => i?.InstanceID == _id);
        if (from < 0) throw new InvalidOperationException($"Room '{_room}' has no instance {_id}.");
        var moved = order[from];
        order.RemoveAt(from);
        order.Insert(Math.Clamp(_index, 0, order.Count), moved);
        (_oldOrder, _oldIds) = (old, room.InstanceCreationOrderIDs);
        Fill(list, order);
        // Both lists get the order, so it stays when the room becomes the first of the game or stops being it.
        if (data.IsVersionAtLeast(2024, 13)) room.InstanceCreationOrderIDs = new() { InstanceIDs = [.. order.Where(i => i is not null).Select(i => i.InstanceID).Distinct()] };
    }

    public override void Revert(GameMakerData data)
    {
        Fill(Order(data), _oldOrder ?? throw new InvalidOperationException("The edit was never applied."));
        if (data.IsVersionAtLeast(2024, 13)) FindRoom(data).InstanceCreationOrderIDs = _oldIds ?? new();
    }
}
