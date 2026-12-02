using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.Util;
using G3MStudio.Localization;
using static G3MLib.DataFile.Models.GameMakerRoom;

namespace G3MStudio.Rooms;

/// <summary>Counterclockwise degrees about a pivot in room pixels, opacity from 0 to 1, and the grid when the picture is repeated.</summary>
public readonly record struct ItemLook(double Rotation, Point Pivot, double Alpha, TileGrid? Grid = null);

/// <summary>A picture repeated over a grid: copy (column, row) is the item's rectangle moved by (column * CellWidth, row * CellHeight). One item instead of one per copy, so the room covers any size.</summary>
public readonly record struct TileGrid(int Columns, int Rows, double CellWidth, double CellHeight);

/// <summary>One textured rectangle of a room: a source rectangle on a texture page and where it lands in room pixels. With a <see cref="TileGrid"/> it is the first copy of a repeated picture.</summary>
public readonly record struct RoomItem(Bitmap Page, Rect Source, Rect Dest, object? Element = null, int Flags = 0, ItemLook? Look = null)
{
    public TileGrid? Grid => Look?.Grid;

    /// <summary>Everything the item covers: its rectangle, or the first and last copy of a grid.</summary>
    public Rect Extent => ExtentAt(Dest);

    private Rect ExtentAt(Rect dest) => Grid is { } g ? dest.Union(dest.Translate(new Vector((g.Columns - 1) * g.CellWidth, (g.Rows - 1) * g.CellHeight))) : dest;

    /// <summary>Game Maker rotates counterclockwise about the instance's position; the item's pivot moves with the item when it is dragged (<paramref name="dest"/> is where the item is now).</summary>
    public Matrix TurnTo(Rect dest) =>
        Matrix.CreateTranslation(-Pivot.X, -Pivot.Y) * Matrix.CreateRotation(-Rotation * Math.PI / 180) * Matrix.CreateTranslation(Pivot.X + dest.X - Dest.X, Pivot.Y + dest.Y - Dest.Y);

    /// <summary>The turn for a copy already drawn at <paramref name="dest"/> (a dragged item): about the pivot moved with it, so the drag itself is not turned.</summary>
    public Matrix TurnDrawnAt(Rect dest) => Matrix.CreateTranslation(Dest.X - dest.X, Dest.Y - dest.Y) * TurnTo(dest);

    /// <summary>The room rectangle the item is drawn in at <paramref name="dest"/>: its rectangle turned about the pivot.</summary>
    public Rect Seen(Rect dest) => Rotation == 0 ? ExtentAt(dest) : Extent.TransformToAABB(TurnTo(dest));

    /// <summary>True when the room point lies on the item as drawn (a turned item is hit where it is turned).</summary>
    public bool Hit(Point room) => Rotation == 0 || !TurnTo(Dest).TryInvert(out var back) ? Extent.Contains(room) : Extent.Contains(back.Transform(room));

    public double Rotation => Look?.Rotation ?? 0;

    public Point Pivot => Look?.Pivot ?? default;

    public double Alpha => Look?.Alpha ?? 1;

    /// <summary>Bit 0 mirrors, bit 1 flips, bit 2 rotates a quarter turn (the tile flags of a tile map, bits 28 to 30 of a tile value).</summary>
    public GameObject? Instance => Element as GameObject;
}

/// <summary>
/// A text item laid out with its font: the text, where its pivot is in the room, the origin inside the text, the scale and the counterclockwise turn in degrees.
/// The room rectangle of the unturned text is the marker's bounds.
/// </summary>
public sealed record RoomText(FormattedText Layout, Point Pivot, Point Origin, double ScaleX, double ScaleY, double Rotation)
{
    /// <summary>Text and pivot moved by <paramref name="delta"/> (a drag in progress).</summary>
    public Matrix At(Vector delta) =>
        Matrix.CreateTranslation(-Origin.X, -Origin.Y) * Matrix.CreateScale(ScaleX, ScaleY) * Matrix.CreateRotation(-Rotation * Math.PI / 180) * Matrix.CreateTranslation(Pivot.X + delta.X, Pivot.Y + delta.Y);
}

/// <summary>A note on the room that is not an element (an effect layer, a layer that scrolls) has no <see cref="Element"/> and cannot be picked. An element drawn as a labelled box so it can be seen and selected (a sequence or a particle system), or as its own text (a text item with <see cref="Text"/>). The caption is laid out once.</summary>
public readonly record struct RoomMarker(Rect Bounds, string Label, object? Element, FormattedText? Caption = null, RoomText? Text = null)
{
    public const double CaptionSize = 11;

    internal static FormattedText MakeCaption(string label) =>
        new(label, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Typeface.Default, CaptionSize, Brushes.White);
}

/// <summary>
/// Draw list of one room, ordered back to front, GMS1 and GMS2 layouts: background layers (colour, sprite, tiled, stretched, blend alpha), tiles with
/// their flags, instances and asset sprites (scale, rotation, alpha), legacy tiles and nine-slice sprites (stretched, repeated or mirrored piece by piece). Sequences, particle systems and text items are boxes.
/// Not drawn: effect layers, a colour layer that is not the deepest drawn one.
/// </summary>
public sealed partial class RoomScene : IDisposable
{
    private const uint TileIndexMask = 0x0007FFFF;

    public required double Width { get; init; }

    public required double Height { get; init; }

    public required List<RoomItem> Items { get; init; }

    public int Skipped { get; init; }

    /// <summary>The room's own background color (Game Maker Studio 1, as 0x00BBGGRR), or null for black.</summary>
    public uint? FillColor { get; init; }

    public List<RoomMarker> Markers { get; init; } = [];

    /// <summary>True when the scene decoded its own pages, and so frees them. Pages from a <see cref="TextureBitmaps"/> belong to it.</summary>
    public bool OwnsPages { get; init; }

    /// <summary>True when the items draw from pieces (each picture cut from its page, see <see cref="TextureBitmaps.GetPiecesAsync"/>) instead of whole pages; an edit patches the scene the same way.</summary>
    public bool Pieces { get; init; }

    /// <summary>The colour-tinted crops the scene made of texture pages (instance, tile and layer blend colours). They always belong to the scene.</summary>
    public List<Bitmap> Tinted { get; init; } = [];

    private Dictionary<object, Rect>? _bounds;

    /// <summary>The drawn bounds of an element (instance, tile or asset), as drawn: a turned element has the box of its turned picture, or null when it is not drawn. The index is built on first use, so a lookup costs the same on a room with 200,000 items.</summary>
    public Rect? BoundsOf(object element)
    {
        if (_bounds is null)
        {
            _bounds = new Dictionary<object, Rect>(ReferenceEqualityComparer.Instance);
            foreach (var item in Items)
                if (item.Element is { } owner) _bounds[owner] = _bounds.TryGetValue(owner, out var seen) ? seen.Union(item.Seen(item.Dest).Normalize()) : item.Seen(item.Dest).Normalize();
            foreach (var marker in Markers)
                if (marker.Element is { } owner) _bounds[owner] = marker.Bounds;
        }

        return _bounds.TryGetValue(element, out var found) ? found : null;
    }

    /// <summary>Frees the texture pages the scene decoded itself.</summary>
    public void Dispose()
    {
        foreach (var crop in Tinted) crop.Dispose();
        if (!OwnsPages) return;
        foreach (var page in Items.Select(i => i.Page).Distinct().Except(Tinted)) page.Dispose();
    }

    /// <summary>Builds the scene with pictures shared through <paramref name="textures"/>; the slow decoding happens off the UI thread.</summary>
    /// <remarks>Each item draws from a piece, its own picture cut from the page: a room keeps a few MB of pictures where whole pages are tens of MB each.</remarks>
    public static async Task<RoomScene> BuildAsync(GameMakerRoom room, TextureBitmaps textures)
    {
        // One pass when every piece is cut already (the usual rebuild after an edit); the first build of a room collects the missing pieces and builds again.
        // The pieces found are kept in a local map too, so the cache dropping one past its budget while the others are cut cannot take a picture from the second build.
        var (found, missing) = (new Dictionary<GameMakerTexturePageItem, Bitmap?>(), new HashSet<GameMakerTexturePageItem>());
        var scene = Build(room, item =>
        {
            if (textures.TryGetPiece(item, out var ready)) return found[item] = ready;
            missing.Add(item);
            return null;
        }, pieces: true, ownsPages: false);
        if (missing.Count == 0) return scene;
        scene.Dispose(); // only crops of this pass; the pieces belong to the cache
        foreach (var (item, piece) in await textures.GetPiecesAsync(missing)) found[item] = piece;
        return Build(room, item => found.GetValueOrDefault(item), pieces: true, ownsPages: false);
    }

    /// <summary>The visible layers in draw order and how many items and markers each made, so a layer can be changed, moved or removed without building the room again.</summary>
    internal List<LayerRun> Runs { get; init; } = [];

    /// <summary>For each tile layer, where the items of row y start inside the layer's run (the last entry is the run's length).</summary>
    internal Dictionary<Layer, int[]> RowStarts { get; init; } = [];

    internal sealed class LayerRun(Layer layer)
    {
        public Layer Layer { get; } = layer;

        public int Items { get; set; }

        public int Markers { get; set; }
    }

    private Dictionary<(Bitmap Page, int X, int Y, int W, int H, uint Rgb), Bitmap?> _crops = [];

    private Rect[]? _seen;

    /// <summary>The rectangle each item is drawn in (<see cref="RoomItem.Seen"/>), parallel to <see cref="Items"/>. Built on first use and kept in step by <see cref="TryPatch"/>.</summary>
    internal Rect[] SeenRects()
    {
        if (_seen is not null && _seen.Length == Items.Count) return _seen;
        _seen = [.. Items.Select(item => item.Seen(item.Dest))];
        return _seen;
    }

    private Dictionary<object, List<int>>? _slots;

    // The positions of each element's items, built on first use. Valid while the item list keeps its length and order.
    private Dictionary<object, List<int>> Slots()
    {
        if (_slots is not null) return _slots;
        _slots = new Dictionary<object, List<int>>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < Items.Count; i++)
        {
            if (Items[i].Element is not { } owner) continue;
            if (!_slots.TryGetValue(owner, out var at)) _slots[owner] = at = [];
            at.Add(i);
        }

        return _slots;
    }

    public static RoomScene Build(GameMakerRoom room) => Build(room, ToBitmap, ownsPages: true);

    // A first pass over the room that decodes nothing and only collects the texture pages its items draw from.
    internal static HashSet<GameMakerEmbeddedTexture> PagesUsedBy(GameMakerRoom room)
    {
        var used = new HashSet<GameMakerEmbeddedTexture>();
        using var probe = Build(room, texture => { used.Add(texture); return null; }, ownsPages: false);
        return used;
    }

    internal static RoomScene Build(GameMakerRoom room, Func<GameMakerEmbeddedTexture, Bitmap?> pageOf, bool ownsPages)
    {
        // Each page is asked for once, however many items sit on it.
        var pages = new Dictionary<GameMakerEmbeddedTexture, Bitmap?>();
        return Build(room, item => item.TexturePage is not { } page ? null : pages.TryGetValue(page, out var known) ? known : pages[page] = pageOf(page), pieces: false, ownsPages);
    }

    private static RoomScene Build(GameMakerRoom room, Func<GameMakerTexturePageItem, Bitmap?> pictureOf, bool pieces, bool ownsPages)
    {
        var build = new Builder(room, pictureOf, pieces);
        var (runs, rowStarts) = (new List<LayerRun>(), new Dictionary<Layer, int[]>());
        if (room.Layers?.Count > 0)
        {
            // Higher depth is further back.
            foreach (var layer in room.Layers.Where(l => l is { IsVisible: true }).OrderByDescending(l => l.LayerDepth))
            {
                var run = new LayerRun(layer);
                var (items, markers) = (build.Items.Count, build.Markers.Count);
                if (AddLayer(build, layer) is { } starts) rowStarts[layer] = starts;
                (run.Items, run.Markers) = (build.Items.Count - items, build.Markers.Count - markers);
                runs.Add(run);
            }
        }
        else
        {
            // Game Maker Studio 1: backgrounds first (the ones set to foreground last), tiles and instances in between in one depth order.
            void AddBackground(Background background) =>
                build.AddPicture(background.BackgroundDefinition?.Texture, background.X, background.Y, background.Stretch, (background.TiledHorizontally, background.TiledVertically), 0);

            foreach (var background in (room.Backgrounds ?? []).Where(b => b is { Enabled: true, Foreground: false })) AddBackground(background);
            var drawn = (room.Tiles ?? []).Select(t => (Depth: t.TileDepth, Draw: (Action)(() => build.AddTile(t, 0, 0, t))))
                .Concat((room.GameObjects ?? []).Select(o => (Depth: o.ObjectDefinition?.Depth ?? 0, Draw: (Action)(() => build.AddInstance(o)))));
            foreach (var (_, draw) in drawn.OrderByDescending(d => d.Depth)) draw();
            foreach (var background in (room.Backgrounds ?? []).Where(b => b is { Enabled: true, Foreground: true })) AddBackground(background);
        }

        return new RoomScene { _crops = build.Crops, Width = room.Width, Height = room.Height, Items = build.Items, Skipped = build.Skipped, OwnsPages = ownsPages, Pieces = pieces, Markers = build.Markers, Tinted = build.Tinted, Runs = runs, RowStarts = rowStarts, FillColor = room.Layers?.Count > 0 ? build.Fill : room.DrawBackgroundColor ? room.BackgroundColor : null };
    }

    // One layer's items and markers, as Build draws them. Returns the row starts of a tile layer, else null.
    private static int[]? AddLayer(Builder build, Layer layer)
    {
        if (layer.InstancesData is { } instances)
        {
            foreach (var o in instances.Instances) build.AddInstance(o);
        }
        else if (layer.AssetsData is { } assets)
        {
            build.AddAssets(layer, assets);
        }
        else if (layer.BackgroundData is { } background)
        {
            build.AddBackgroundLayer(layer, background);
        }
        else if (layer.LayerType == LayerType.Effect)
        {
            build.AddNote(new Rect(0, build.Notes++ * 16, 200, 16), Loc.Current.Format("rooms.noteEffect", ("type", layer.EffectType?.Content ?? layer.EffectData?.EffectType?.Content ?? "?")));
        }
        else if (layer.TilesData is { Background.Texture: { } tpag })
        {
            var rows = layer.TilesData.TileData?.Length ?? 0;
            var starts = new int[rows + 1];
            AddTiles(build, layer, tpag, 0, rows - 1, starts);
            return starts;
        }

        return null;
    }

    // Adds the items of the tile rows from..to and writes where each row starts (relative to the first item added) into starts[from..to + 1].
    private static void AddTiles(Builder build, Layer layer, GameMakerTexturePageItem tpag, int from, int to, int[] starts)
    {
        var first = build.Items.Count;
        var row = from;
        foreach (var (source, dest, flags, y) in TileRows(layer, tpag, from, to))
        {
            for (; row <= y; row++) starts[row] = build.Items.Count - first;
            build.Add(tpag, (source, dest), null, flags);
        }

        for (; row <= to + 1; row++) starts[row] = build.Items.Count - first;
    }

    // The renderer mirrors, flips and turns a piece about its own centre. A piece that is not the whole cell must therefore sit where the transformed cell puts it:
    // its centre moves about the cell's centre in the same order (mirror, flip, quarter turn).
    private static Rect AfterFlags(Rect piece, Rect cell, int flags)
    {
        var (vx, vy) = (piece.Center.X - cell.Center.X, piece.Center.Y - cell.Center.Y);
        if ((flags & 1) != 0) vx = -vx;
        if ((flags & 2) != 0) vy = -vy;
        if ((flags & 4) != 0) (vx, vy) = (-vy, vx);
        var centre = new Point(cell.Center.X + vx, cell.Center.Y + vy);
        return new Rect(centre.X - piece.Width / 2, centre.Y - piece.Height / 2, piece.Width, piece.Height);
    }

    internal static IEnumerable<(Rect Source, Rect Dest, int Flags)> TileRects(Layer layer, GameMakerTexturePageItem tpag) =>
        TileRows(layer, tpag, 0, int.MaxValue).Select(t => (t.Source, t.Dest, t.Flags));

    // The cells of the rows from..to (both included), row by row, each with its row.
    private static IEnumerable<(Rect Source, Rect Dest, int Flags, int Row)> TileRows(Layer layer, GameMakerTexturePageItem tpag, int from, int to)
    {
        // The page may hold the sheet without its empty margin (it starts at Target): a cell is cut to what is stored and moved back by that margin.
        var stored = new Rect(tpag.TargetX, tpag.TargetY, tpag.SourceWidth, tpag.SourceHeight);
        if (layer.TilesData is not { Background: { } bg, TileData: { } rows }) yield break;
        int tw = (int)bg.GMS2TileWidth, th = (int)bg.GMS2TileHeight, bx = (int)bg.GMS2OutputBorderX, by = (int)bg.GMS2OutputBorderY, columns = Math.Max(1, (int)bg.GMS2TileColumns);
        for (var y = Math.Max(0, from); y < rows.Length && y <= to; y++)
        {
            for (var x = 0; x < rows[y].Length; x++)
            {
                var index = (int)(rows[y][x] & TileIndexMask);
                if (index == 0) continue;
                var source = new Rect(index % columns * (tw + 2 * bx) + bx, index / columns * (th + 2 * by) + by, tw, th);
                var dest = new Rect(layer.XOffset + x * tw, layer.YOffset + y * th, tw, th);
                var cut = source.Intersect(stored);
                if (cut.Width <= 0 || cut.Height <= 0) continue;
                var flags = (int)((rows[y][x] >> 28) & 7);
                var piece = new Rect(dest.X + cut.X - source.X, dest.Y + cut.Y - source.Y, cut.Width, cut.Height);
                yield return (cut.Translate(new Vector(-tpag.TargetX, -tpag.TargetY)), flags == 0 ? piece : AfterFlags(piece, dest, flags), flags, y);
            }
        }
    }

    internal static WriteableBitmap? ToBitmap(GameMakerEmbeddedTexture texture) => ToBitmap(DecodePage(texture));

    /// <summary>The slow part, decoding the page to raw pixels. It reads only the model and may run on any thread.</summary>
    internal static GMImage? DecodePage(GameMakerEmbeddedTexture texture) => DecodePage(texture.TextureData?.Image);

    internal static GMImage? DecodePage(GMImage? image) => image is null || image.Width <= 1 ? null : image.ConvertToRawBgra();

    /// <summary>The cheap part, copying raw pixels into a bitmap. Needs the UI thread.</summary>
    internal static WriteableBitmap? ToBitmap(GMImage? raw)
    {
        if (raw is null) return null;
        var bitmap = new WriteableBitmap(new PixelSize(raw.Width, raw.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using var locked = bitmap.Lock();
        for (var row = 0; row < raw.Height; row++)
            Marshal.Copy(raw.GetData(), row * raw.Width * 4, locked.Address + row * locked.RowBytes, raw.Width * 4);
        return bitmap;
    }

    /// <summary>A generated room of columns x rows tiles of 16 px, for machines without game files.</summary>
    public static RoomScene Synthetic(int columns, int rows)
    {
        const int tile = 16;
#pragma warning disable CA2000 // owned by the scene, which disposes it
        var page = new WriteableBitmap(new PixelSize(256, tile), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using (var locked = page.Lock())
        {
            var pixels = new byte[256 * tile * 4];
            for (var i = 0; i < pixels.Length; i += 4)
            {
                var cell = i / 4 % 256 / tile;
                pixels[i] = (byte)(cell * 16);
                pixels[i + 1] = (byte)(255 - cell * 16);
                pixels[i + 2] = (byte)((i / 4 / 256 + cell) * 8);
                pixels[i + 3] = 255;
            }

            Marshal.Copy(pixels, 0, locked.Address, pixels.Length);
        }

        var items = new List<RoomItem>(columns * rows);
        for (var y = 0; y < rows; y++)
            for (var x = 0; x < columns; x++)
                items.Add(new RoomItem(page, new Rect((x * 7 + y * 3) % 16 * tile, 0, tile, tile), new Rect(x * tile, y * tile, tile, tile)));
        return new RoomScene { Width = columns * tile, Height = rows * tile, Items = items };
    }
}
