using System.Collections;
using G3MLib.DataFile;

namespace G3MStudio.Core.Workspace;

/// <summary>
/// Moves a resource in its list (UTMT-TREE-08): one place up or down, to the top or the bottom, or onto the place of another resource of the type; the resources in between each move one place.
/// Asset indexes in GML follow the list order, so this changes the index of every resource it passes. References held by the data file are by object, so they follow on their own;
/// numbers in code that stand for an index do not (see <see cref="AssetNumbersApply.FindIdUsesAsync"/>). Empty slots of the list keep their place. Undo puts the old order back.
/// </summary>
public sealed class ResourceMoveCommand : EditCommand
{
    public const string Name = "move";

    /// <summary>Targets that stand for an end of the list instead of a resource name.</summary>
    public const string Top = "@top", Bottom = "@bottom";

    private readonly string _type, _name, _to;
    private readonly int _by;
    private object?[] _before = [];
    private int[] _slots = []; // the list positions the last Apply rearranged

    /// <summary>Moves the resource by a number of places: negative is up, positive is down.</summary>
    public ResourceMoveCommand(string type, string name, int by) : this(type, name, by, "")
    {
    }

    private ResourceMoveCommand(string type, string name, int by, string to)
    {
        (_type, _name, _by, _to) = (type, name, by, to);
        var args = new Dictionary<string, string> { ["type"] = type, ["name"] = name, ["by"] = by.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        if (to.Length > 0) args["to"] = to;
        Args = args;
    }

    /// <summary>Moves the resource onto the place of <paramref name="target"/> (a resource name, <see cref="Top"/> or <see cref="Bottom"/>).</summary>
    public static ResourceMoveCommand To(string type, string name, string target) => new(type, name, 0, target);

    public override string Kind => Name;

    public override string Editor => "explorer";

    public override IReadOnlyDictionary<string, string> Args { get; }

    public static ResourceMoveCommand FromArgs(IReadOnlyDictionary<string, string> a) =>
        new(a["type"], a["name"], int.Parse(a["by"], System.Globalization.CultureInfo.InvariantCulture), a.GetValueOrDefault("to") ?? "");

    /// <summary>The list of a type that can be reordered, or null (data types and the Game group are not reordered).</summary>
    private static IList? ListOf(GameMakerData data, string type) =>
        ResourceTypes.All.FirstOrDefault(t => t.Key == type && !t.IsData && t.Key != "general") is { List: { } list } ? list(data) : null;

    /// <summary>The list positions of the resource and of the place it moves to, or null when it cannot move there (an end of the list, a name that is not in the list).</summary>
    private static (int From, int To, (int Slot, string Name)[] Slots)? Places(IList list, string name, int by, string to)
    {
        (int Slot, string Name)[] slots = [.. list.Cast<object?>().SelectMany((item, i) => item is null ? [] : new[] { (i, ResourceTypes.NameOf(item)) })];
        var from = Array.FindLastIndex(slots, s => s.Name == name);
        if (from < 0) return null;
        var target = to switch
        {
            "" => from + by,
            Top => 0,
            Bottom => slots.Length - 1,
            _ => Array.FindLastIndex(slots, s => s.Name == to),
        };
        return target < 0 || target >= slots.Length || target == from ? null : (from, target, slots);
    }

    public static bool CanMove(GameMakerData data, string type, string name, int by) => ListOf(data, type) is { } list && Places(list, name, by, "") is not null;

    /// <summary>Whether the resource can move onto the place of <paramref name="target"/> (a resource name, <see cref="Top"/> or <see cref="Bottom"/>).</summary>
    public static bool CanMoveTo(GameMakerData data, string type, string name, string target) => ListOf(data, type) is { } list && Places(list, name, 0, target) is not null;

    /// <summary>The names of the resources whose index changes when the move is made, the moved one first; empty when it cannot be made.</summary>
    public static IReadOnlyList<string> Affected(GameMakerData data, string type, string name, int by, string to = "")
    {
        if (ListOf(data, type) is not { } list || Places(list, name, by, to) is not var (from, target, slots)) return [];
        var (low, high) = (Math.Min(from, target), Math.Max(from, target));
        return [name, .. slots[low..(high + 1)].Select(s => s.Name).Where(n => n != name)];
    }

    public override void Apply(GameMakerData data)
    {
        var list = ListOf(data, _type) ?? throw new InvalidOperationException($"{_type} entries cannot be reordered.");
        var (from, target, slots) = Places(list, _name, _by, _to) ?? throw new InvalidOperationException($"'{_name}' cannot move there.");
        var (low, high) = (Math.Min(from, target), Math.Max(from, target));
        int[] span = [.. slots[low..(high + 1)].Select(s => s.Slot)];
        _before = [.. span.Select(i => list[i])];
        var moved = new List<object?>(_before);
        var item = moved[from - low];
        moved.RemoveAt(from - low);
        moved.Insert(target - low, item);
        foreach (var (slot, value) in span.Zip(moved)) list[slot] = value;
        _slots = span;
    }

    public override void Revert(GameMakerData data)
    {
        if (ListOf(data, _type) is not { } list || _slots.Length == 0) return;
        foreach (var (slot, value) in _slots.Zip(_before)) list[slot] = value;
    }
}
