using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Core.ModPack;

/// <summary>What happened to a resource going from the left file to the right file. Unchecked: it is in both, everything that could be read matches, and its pictures or audio could not be read, so whether they changed is not known.</summary>
public enum ChangeKind { Added, Removed, Changed, Unchecked }

/// <summary>The content of a resource in both files that could not be read: <see cref="Fingerprinter.Pictures"/> or <see cref="Fingerprinter.Audio"/>, and in which file.</summary>
public sealed record UnreadContent(string Part, bool Left, bool Right);

/// <summary>One resource that differs. Type is the Explorer type key (sprites, objects, code...); a hash is the content hash in that file, null when it is not there.</summary>
public sealed record DiffItem(string Type, string Name, ChangeKind Kind, string? LeftHash, string? RightHash)
{
    public string Key => ResourceTypes.KeyOf(Type, Name);

    /// <summary>Content that was not compared because it could not be read; null when all of it was.</summary>
    public UnreadContent? Unread { get; init; }
}

/// <summary>One property whose value differs; a side that lacks the property has null.</summary>
public sealed record PropertyChange(string Path, string? Left, string? Right);

/// <summary>One room instance that differs, found by its instance id.</summary>
public sealed record InstanceChange(uint Id, string ObjectName, ChangeKind Kind, string Detail);

/// <summary>Which items to show: types (empty means all), kinds (empty means all) and a text the name contains.</summary>
public sealed record DiffFilter(IReadOnlyCollection<string> Types, IReadOnlyCollection<ChangeKind> Kinds, string Text = "");

public sealed record DiffResult(IReadOnlyList<DiffItem> Items)
{
    public int Count(ChangeKind kind) => Items.Count(i => i.Kind == kind);

    public IReadOnlyList<DiffItem> Where(DiffFilter filter) =>
        [.. Items.Where(i => (filter.Types.Count == 0 || filter.Types.Contains(i.Type)) && (filter.Kinds.Count == 0 || filter.Kinds.Contains(i.Kind))
            && (filter.Text.Length == 0 || i.Name.Contains(filter.Text, StringComparison.OrdinalIgnoreCase)))];

    /// <summary>Items grouped by type in the order of the Explorer.</summary>
    public static IEnumerable<IGrouping<string, DiffItem>> ByType(IEnumerable<DiffItem> items) =>
        items.GroupBy(i => i.Type).OrderBy(g => Array.IndexOf(CopyPlanner.Supported, g.Key));
}

/// <summary>Compares two loaded data files resource by resource (the types a copy supports) and, for one resource, in detail.</summary>
public static class DataDiff
{
    /// <summary>Hold the read locks of both files when called off the UI thread.</summary>
    public static DiffResult Compare(GameMakerData left, GameMakerData right, CancellationToken cancellationToken = default) => Compare(left, right, null, null, cancellationToken);

    /// <summary>
    /// Compares two data files by content. A path lets the comparison read what is kept beside that file (audio group files, streamed sounds); with null, or when such a file
    /// or an external texture page is not there, the resource is compared without that content: Changed when the rest differs, else Unchecked. Nothing that could not be read is called unchanged.
    /// </summary>
    public static DiffResult Compare(GameMakerData left, GameMakerData right, string? leftPath, string? rightPath, CancellationToken cancellationToken = default)
    {
        using var l = new Fingerprinter(left, leftPath);
        using var r = new Fingerprinter(right, rightPath);
        var items = new List<DiffItem>();
        foreach (var type in CopyPlanner.Supported)
        {
            var (a, b) = (Names(left, type), Names(right, type));
            foreach (var name in a.Union(b))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (hashLeft, hashRight) = (a.Contains(name) ? l.Of(type, name) : null, b.Contains(name) ? r.Of(type, name) : null);
                if (hashLeft is null || hashRight is null)
                {
                    if (hashLeft != hashRight) items.Add(new DiffItem(type, name, hashLeft is null ? ChangeKind.Added : ChangeKind.Removed, hashLeft, hashRight));
                    continue;
                }

                var (unreadLeft, unreadRight) = (l.Unread(type, name), r.Unread(type, name));
                if (unreadLeft is null && unreadRight is null)
                {
                    // Equal library hashes settle it, unless one side has a sound whose audio the library cannot see; different ones are checked by content (a renumbered sound entry is not a change).
                    if (hashLeft == hashRight && !l.NeedsContent(type, name) && !r.NeedsContent(type, name)) continue;
                    var (contentLeft, contentRight) = (l.Content(type, name), r.Content(type, name));
                    if (contentLeft is null || contentRight is null) items.Add(Unread(l, r, new DiffItem(type, name, ChangeKind.Unchecked, hashLeft, hashRight) { Unread = new UnreadContent(Fingerprinter.Audio, contentLeft is null, contentRight is null) }));
                    else if (contentLeft != contentRight) items.Add(new DiffItem(type, name, ChangeKind.Changed, hashLeft, hashRight));
                }
                else
                {
                    items.Add(Unread(l, r, new DiffItem(type, name, ChangeKind.Unchecked, hashLeft, hashRight) { Unread = new UnreadContent(unreadLeft ?? unreadRight ?? "", unreadLeft is not null, unreadRight is not null) }));
                }
            }
        }

        return new DiffResult(items);
    }

    // An item whose content could not all be read: Changed when what could be read differs, else it stays Unchecked.
    private static DiffItem Unread(Fingerprinter left, Fingerprinter right, DiffItem item) =>
        left.Shape(item.Type, item.Name) != right.Shape(item.Type, item.Name) || FramesDiffer(left, right, item.Type, item.Name) ? item with { Kind = ChangeKind.Changed } : item;

    // A frame both files can read that differs, so a picture change is not hidden by another frame that cannot be read.
    private static bool FramesDiffer(Fingerprinter left, Fingerprinter right, string type, string name)
    {
        if (type is not ("sprites" or "tileSets" or "fonts")) return false;
        var (a, b) = (left.Frames(type, name), right.Frames(type, name));
        return a.Zip(b).Any(f => f.First is not null && f.Second is not null && f.First != f.Second);
    }

    private static HashSet<string> Names(GameMakerData data, string type) =>
        [.. ResourceTypes.All.First(t => t.Key == type).Items(data)?.Select(ResourceTypes.NameOf).Where(n => n.Length > 0) ?? []];

    /// <summary>The properties that differ, matched by path.</summary>
    public static IReadOnlyList<PropertyChange> Properties(GameMakerData left, GameMakerData right, string type, string name)
    {
        Dictionary<string, string> Rows(GameMakerData d) => PropertyModel.FindRoot(d, type, name) is { } root
            ? PropertyModel.Describe(root).GroupBy(r => r.Path).ToDictionary(g => g.Key, g => g.First().Value) : [];
        var (a, b) = (Rows(left), Rows(right));
        return [.. a.Keys.Union(b.Keys).Where(k => a.GetValueOrDefault(k) != b.GetValueOrDefault(k))
            .Select(k => new PropertyChange(k, a.GetValueOrDefault(k), b.GetValueOrDefault(k)))];
    }

    /// <summary>The text of a code entry for the code view: GML when the decompiler can read it, else the assembly. Null when the file has no such entry.</summary>
    public static string? CodeOf(GameMakerData data, string entry)
    {
        if (data.Code.ByName(entry) is null) return null;
        try
        {
            return CodeText.Decompile(data, entry);
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or ArgumentException or IndexOutOfRangeException)
        {
            return CodeText.Disassemble(data, entry);
        }
    }

    /// <summary>The instances that were added, removed or changed (moved, scaled, turned, another object) between two versions of a room.</summary>
    public static IReadOnlyList<InstanceChange> Instances(GameMakerData left, GameMakerData right, string room)
    {
        Dictionary<uint, GameMakerRoom.GameObject> Of(GameMakerData d) => d.Rooms.FirstOrDefault(r => r?.Name?.Content == room) is { } found
            ? Fingerprinter.InstancesOf(found).ToDictionary(i => i.InstanceID) : [];
        var (a, b) = (Of(left), Of(right));
        var changes = new List<InstanceChange>();
        foreach (var id in a.Keys.Union(b.Keys).Order())
        {
            var (x, y) = (a.GetValueOrDefault(id), b.GetValueOrDefault(id));
            if (x is null || y is null) changes.Add(new InstanceChange(id, Describe(x ?? y), x is null ? ChangeKind.Added : ChangeKind.Removed, At(x ?? y)));
            else if (Describe(x) != Describe(y) || At(x) != At(y)) changes.Add(new InstanceChange(id, Describe(y), ChangeKind.Changed, $"{Describe(x)} {At(x)} > {Describe(y)} {At(y)}"));
        }

        return changes;
    }

    private static string Describe(GameMakerRoom.GameObject? instance) => instance?.ObjectDefinition?.Name?.Content ?? "";

    private static string At(GameMakerRoom.GameObject? i) => i is null ? "" : FormattableString.Invariant($"({i.X}, {i.Y}) x{i.ScaleX}/{i.ScaleY} r{i.Rotation}");
}
