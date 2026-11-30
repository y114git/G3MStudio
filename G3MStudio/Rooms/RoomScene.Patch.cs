using Avalonia.Media.Imaging;
using G3MLib.DataFile.Models;
using static G3MLib.DataFile.Models.GameMakerRoom;

namespace G3MStudio.Rooms;

// Changes to the draw list in place, for the edits of the room editor. Each returns false when the room must be built again; a scene that was changed
// halfway is then thrown away by the caller, so no step has to undo itself.
public sealed partial class RoomScene
{
    /// <summary>The picture of an item for a patch: found is false when it is not ready yet (the patch then gives up), true with a null bitmap when the item has no picture.</summary>
    internal delegate bool PictureLookup(GameMakerTexturePageItem item, out Bitmap? picture);

    private static Func<GameMakerTexturePageItem, Bitmap?> Watch(PictureLookup lookup, Action missing) => item =>
    {
        if (!lookup(item, out var picture)) missing();
        return picture;
    };

    // A builder that keeps the tint crops of this scene: a tinted instance edited again finds its crop, and a new one goes into the list the scene disposes.
    private Builder Fresh(GameMakerRoom room, Func<GameMakerTexturePageItem, Bitmap?> pictureOf) => new(room, pictureOf, Pieces) { Crops = _crops, Tinted = Tinted };

    private const int MaxInserts = 50;

    private int StartOf(int run)
    {
        var start = 0;
        for (var i = 0; i < run; i++) start += Runs[i].Items;
        return start;
    }

    private int MarkerStartOf(int run)
    {
        var start = 0;
        for (var i = 0; i < run; i++) start += Runs[i].Markers;
        return start;
    }

    private void Moved()
    {
        (_slots, _seen, _bounds) = (null, null, null);
    }

    /// <summary>
    /// Draws the given instances again in place (a move, a turn, a scale, a flip), puts instances that came back or were added at their place in their layer,
    /// and drops those that are gone from the room, without building the whole room.
    /// False when the draw list must be built again: an instance changed its number of items (its sprite changed), it is tinted, or a page is not decoded yet.
    /// </summary>
    internal bool TryPatch(GameMakerRoom room, IReadOnlyCollection<GameObject> changed, IReadOnlySet<uint> gone, PictureLookup pictureOf)
    {
        var lacking = false;
        var watched = Watch(pictureOf, () => lacking = true);
        var slots = Slots();
        var fresh = new List<(List<int> At, List<RoomItem> Items)>(changed.Count);
        var inserts = new List<(GameObject Instance, List<RoomItem> Items)>();
        foreach (var instance in changed)
        {
            var build = Fresh(room, watched);
            build.AddInstance(instance);
            var at = slots.GetValueOrDefault(instance) ?? [];
            if (lacking || (at.Count != build.Items.Count && at.Count > 0)) return false;

            if (at.Count == 0) inserts.Add((instance, build.Items));
            else fresh.Add((at, build.Items));
        }

        // Each insertion moves the items behind it, so the slots are made again for the next one; for many of them one full build is cheaper.
        if (inserts.Count > MaxInserts) return false;
        foreach (var (at, items) in fresh)
            foreach (var (slot, item) in at.Zip(items))
            {
                Items[slot] = item;
                _seen?[slot] = item.Seen(item.Dest);
            }

        if (gone.Count > 0 && !Remove(gone)) return false;
        foreach (var (instance, items) in inserts)
            if (items.Count > 0 && !Insert(room, instance, items)) return false;
        _bounds = null;
        return true;
    }

    // Takes the items of the instances out and counts them off their layers.
    private bool Remove(IReadOnlySet<uint> gone)
    {
        var total = 0;
        var ends = Runs.Select(r => total += r.Items).ToArray();
        var kept = new List<RoomItem>(Items.Count);
        var run = 0;
        for (var i = 0; i < Items.Count; i++)
        {
            while (run < ends.Length && i >= ends[run]) run++;
            if (Items[i].Element is GameObject o && gone.Contains(o.InstanceID))
            {
                if (run < Runs.Count) Runs[run].Items--;
                continue;
            }

            kept.Add(Items[i]);
        }

        Items.Clear();
        Items.AddRange(kept);
        Moved();
        return true;
    }

    // Puts the items of an instance after those of the instance before it in its layer (or at the start of the layer); nothing is drawn when the layer is hidden.
    private bool Insert(GameMakerRoom room, GameObject instance, List<RoomItem> items)
    {
        if (room.Layers?.FirstOrDefault(l => l.InstancesData?.Instances.Contains(instance) == true) is not { } layer) return false;
        var run = Runs.FindIndex(r => r.Layer == layer);
        if (run < 0) return true;
        var list = layer.InstancesData.Instances;
        var slots = Slots();
        var at = StartOf(run);
        for (var before = list.IndexOf(instance) - 1; before >= 0; before--)
        {
            if (!slots.TryGetValue(list[before], out var found)) continue;
            at = found[^1] + 1;
            break;
        }

        Items.InsertRange(at, items);
        Runs[run].Items += items.Count;
        Moved();
        return true;
    }

    /// <summary>Draws the rows <paramref name="firstRow"/> to <paramref name="lastRow"/> of a tile layer again, after cells changed.</summary>
    internal bool TryPatchTiles(GameMakerRoom room, Layer layer, int firstRow, int lastRow, PictureLookup pictureOf)
    {
        var run = Runs.FindIndex(r => r.Layer == layer);
        if (run < 0 || !RowStarts.TryGetValue(layer, out var starts)) return true; // not drawn (hidden, or no tile set picture)
        if (layer.TilesData is not { Background.Texture: { } tpag } || (layer.TilesData.TileData?.Length ?? 0) + 1 != starts.Length) return false;
        (firstRow, lastRow) = (Math.Max(0, firstRow), Math.Min(starts.Length - 2, lastRow));
        if (firstRow > lastRow) return true;
        var lacking = false;
        var build = Fresh(room, Watch(pictureOf, () => lacking = true));
        var local = new int[starts.Length];
        AddTiles(build, layer, tpag, firstRow, lastRow, local);
        if (lacking) return false;
        var start = StartOf(run);
        var (from, to) = (start + starts[firstRow], start + starts[lastRow + 1]);
        var first = starts[firstRow];
        Items.RemoveRange(from, to - from);
        Items.InsertRange(from, build.Items);
        var delta = build.Items.Count - (to - from);
        for (var y = firstRow; y <= lastRow; y++) starts[y] = first + local[y];
        for (var y = lastRow + 1; y < starts.Length; y++) starts[y] += delta;
        Runs[run].Items += delta;
        Moved();
        return true;
    }

    /// <summary>
    /// Brings a layer in line with the model after its visibility or depth changed: a layer that is hidden loses its items, a layer that is shown gets them built (once), and one that
    /// changed depth moves its items to the place of the new depth. Only instance, tile and asset layers; the others (colour, background, effect) build the room again.
    /// </summary>
    internal bool TryPatchLayer(GameMakerRoom room, Layer layer, PictureLookup pictureOf)
    {
        if (layer.InstancesData is null && layer.TilesData is null && layer.AssetsData is null) return false;
        var run = Runs.FindIndex(r => r.Layer == layer);
        List<RoomItem>? items = null;
        List<RoomMarker>? markers = null;
        var made = new LayerRun(layer);
        if (run >= 0)
        {
            var (start, markerStart) = (StartOf(run), MarkerStartOf(run));
            made = Runs[run];
            items = Items.GetRange(start, made.Items);
            markers = Markers.GetRange(markerStart, made.Markers);
            Items.RemoveRange(start, made.Items);
            Markers.RemoveRange(markerStart, made.Markers);
            Runs.RemoveAt(run);
        }

        if (!layer.IsVisible)
        {
            RowStarts.Remove(layer);
            Moved();
            return true;
        }

        if (items is null)
        {
            var lacking = false;
            var build = Fresh(room, Watch(pictureOf, () => lacking = true));
            var starts = AddLayer(build, layer);
            if (lacking || build.Fill is not null) return false;
            if (starts is not null) RowStarts[layer] = starts;
            (items, markers) = (build.Items, build.Markers);
            (made.Items, made.Markers) = (items.Count, markers.Count);
        }

        // Higher depth is further back; layers of the same depth keep the order of the room.
        (int Depth, int Order) Key(Layer l) => (-l.LayerDepth, room.Layers?.IndexOf(l) ?? 0);
        var at = Runs.FindIndex(r => Key(r.Layer).CompareTo(Key(layer)) > 0);
        if (at < 0) at = Runs.Count;
        Items.InsertRange(StartOf(at), items);
        Markers.InsertRange(MarkerStartOf(at), markers ?? []);
        Runs.Insert(at, made);
        Moved();
        return true;
    }
}
