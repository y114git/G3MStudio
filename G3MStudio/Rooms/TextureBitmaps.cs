using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.Util;

namespace G3MStudio.Rooms;

/// <summary>
/// The texture pages of the open data file as bitmaps, decoded when first asked for and kept while they fit the byte <see cref="DefaultBudget"/> (the least recently asked go first), or until the workspace closes.
/// A room asks for pieces instead: the stored rectangle of one texture page item as its own small bitmap, so a room holds the pictures it draws and not every page they sit on.
/// Decoding a page takes a few hundred milliseconds, so it runs on a pool thread under the model's read lock; only the copy into a bitmap
/// happens on the UI thread. Ask from the UI thread.
/// </summary>
public sealed partial class TextureBitmaps(ModelLock? gate = null, long budget = TextureBitmaps.DefaultBudget) : IDisposable
{
    // Keyed by the page, or by a Piece for the cut of one item. The picture a decode started from: an edit swaps the page's image, so a bitmap of an older image is never handed out again.
    private readonly Dictionary<object, (Task<Bitmap?> Bitmap, object? Source, long Stamp)> _pages = [];
    private long _clock;

    // A piece is named by its item and the rectangle it had when it was cut: an item moved by a repack gets a new piece.
    private sealed record Piece(GameMakerTexturePageItem Item, int X, int Y, int Width, int Height)
    {
        public static Piece Of(GameMakerTexturePageItem item) => new(item, item.SourceX, item.SourceY, item.SourceWidth, item.SourceHeight);
    }

    /// <summary>The decoded pages the cache keeps, in bytes of pixels. A page an open view still draws stays alive through that view; only the cache lets go.</summary>
    public const long DefaultBudget = 128L << 20;

    /// <summary>The byte budget; Settings changes it while the file is open.</summary>
    public long Budget { get; set; } = budget;

    // The newest bitmap of each replaced picture. A view may still draw an older one until its new scene is built (nothing orders the two), so a bitmap is never disposed
    // when it is replaced: older ones are left to the finalizer, the newest is disposed with the workspace.
    private readonly List<(GameMakerEmbeddedTexture Texture, Task<Bitmap?> Bitmap)> _retired = [];

    /// <summary>The page as a bitmap, or null when it has no picture (an empty or unsupported page). Asking twice shares one decode; a page whose image was replaced is decoded again.</summary>
    public Task<Bitmap?> GetAsync(GameMakerEmbeddedTexture texture)
    {
        var source = texture.TextureData?.Image;
        if (_pages.TryGetValue(texture, out var page) && ReferenceEquals(page.Source, source))
        {
            _pages[texture] = page with { Stamp = ++_clock };
            return page.Bitmap;
        }

        if (page.Bitmap is not null) Retire(texture, page.Bitmap);
        var decode = DecodeAsync(texture);
        _pages[texture] = (decode, source, ++_clock);
        return decode;
    }

    /// <summary>True with the bitmap (null for a page without a picture) when the page is decoded already and its image is unchanged; nothing is started. For a rebuild that must not wait.</summary>
    public bool TryGet(GameMakerEmbeddedTexture texture, out Bitmap? bitmap) => TryGet(texture, texture.TextureData?.Image, out bitmap);

    /// <summary>
    /// True with the item's picture as its own bitmap (null when there is none to cut) when it is cut already, or is cut now from its decoded page, and the page is unchanged.
    /// No decode is started. For a rebuild that must not wait.
    /// </summary>
    public bool TryGetPiece(GameMakerTexturePageItem item, out Bitmap? bitmap)
    {
        var (key, source) = (Piece.Of(item), item.TexturePage?.TextureData?.Image);
        if (TryGet(key, source, out bitmap)) return true;
        if (item.TexturePage is not { } texture || !TryGet(texture, source, out var whole)) return false;
        // Copying a piece out of a decoded page takes microseconds, so an instance of a sprite the room did not draw before still patches in place.
#pragma warning disable CA2000 // kept by the cache, which disposes it with the workspace
        bitmap = whole is WriteableBitmap page ? Cut(page, key) : null;
#pragma warning restore CA2000
        if (bitmap is not null) BitmapPressure.Track(bitmap, Bytes(bitmap));
        _pages[key] = (Task.FromResult(bitmap), source, ++_clock);
        Enforce([key]);
        return true;
    }

    private bool TryGet(object key, object? source, out Bitmap? bitmap)
    {
        bitmap = null;
        if (!_pages.TryGetValue(key, out var page) || !ReferenceEquals(page.Source, source) || !page.Bitmap.IsCompletedSuccessfully) return false;
        _pages[key] = page with { Stamp = ++_clock };
        // Completed successfully (checked above), so Result does not block.
        bitmap = page.Bitmap.Result;
        return true;
    }

    /// <summary>
    /// Cuts the pictures of these items out of their pages, each page decoded once (or none, when the whole page is decoded already), one page at a time so only one raw page is in memory.
    /// Afterwards <see cref="TryGetPiece"/> finds each one: the pieces of one call stay together, past the budget when they must, until later asks push them out. The returned map holds every one either way.
    /// </summary>
    public async Task<Dictionary<GameMakerTexturePageItem, Bitmap?>> GetPiecesAsync(IEnumerable<GameMakerTexturePageItem> items)
    {
        var cuts = new Dictionary<GameMakerTexturePageItem, Task<Bitmap?>>();
        // The picture of each page is taken with the rectangles: an edit while an earlier page decodes leaves a piece of the older picture, never a mix, and the next ask cuts it again.
        var fresh = new Dictionary<GameMakerEmbeddedTexture, (GMImage? Source, List<(Piece Key, TaskCompletionSource<Bitmap?> Done)> List)>();
        var asked = new HashSet<object>(); // one room's pieces never push each other out of the cache, nor does a page decoded meanwhile
        _busy.Add(asked);
        try
        {
            return await CutAllAsync(items, cuts, fresh, asked);
        }
        finally
        {
            _busy.Remove(asked);
        }
    }

    /// <summary>The picture of one item as its own bitmap (see <see cref="GetPiecesAsync"/>), so a view keeps its piece alive and not the whole decoded page.</summary>
    public async Task<Bitmap?> GetPieceAsync(GameMakerTexturePageItem item) => (await GetPiecesAsync([item]))[item];

    private async Task<Dictionary<GameMakerTexturePageItem, Bitmap?>> CutAllAsync(
        IEnumerable<GameMakerTexturePageItem> items,
        Dictionary<GameMakerTexturePageItem, Task<Bitmap?>> cuts,
        Dictionary<GameMakerEmbeddedTexture, (GMImage? Source, List<(Piece Key, TaskCompletionSource<Bitmap?> Done)> List)> fresh,
        HashSet<object> asked)
    {
        foreach (var item in items.Distinct())
        {
            if (item.TexturePage is not { } texture)
            {
                cuts[item] = Task.FromResult<Bitmap?>(null); // no page, no picture
                continue;
            }

            var (key, source) = (Piece.Of(item), texture.TextureData?.Image);
            asked.Add(key);
            if (_pages.TryGetValue(key, out var known) && ReferenceEquals(known.Source, source))
            {
                _pages[key] = known with { Stamp = ++_clock };
                cuts[item] = known.Bitmap;
                continue;
            }

            var done = new TaskCompletionSource<Bitmap?>(TaskCreationOptions.RunContinuationsAsynchronously); // a waiting build resumes after this call, not inside its loop
            _pages[key] = (done.Task, source, ++_clock);
            cuts[item] = done.Task;
            if (!fresh.TryGetValue(texture, out var page)) fresh[texture] = page = (source, []);
            page.List.Add((key, done));
        }

        foreach (var (texture, (source, list)) in fresh)
        {
            try
            {
                GMImage? raw = null;
                if (!TryGet(texture, source, out var whole))
                    raw = await Task.Run(() =>
                    {
                        using (gate?.Read()) return RoomScene.DecodePage(source);
                    });
                foreach (var (key, done) in list)
                {
#pragma warning disable CA2000 // kept by the cache, which disposes it with the workspace
                    var cut = whole is WriteableBitmap page ? Cut(page, key) : raw is null ? null : Cut(raw, key);
#pragma warning restore CA2000
                    if (cut is not null) BitmapPressure.Track(cut, Bytes(cut));
                    done.SetResult(cut);
                }

                Enforce(asked);
            }
            catch (Exception e)
            {
                // The failed pieces leave the cache, so the next ask tries again instead of failing for good. A piece cut before the failure stays: the cache owns its bitmap.
                foreach (var (key, done) in list)
                {
                    // A file closed during the cut has no picture left to show; a failure there would reach only the callers that still wait.
                    var failed = e is ObjectDisposedException ? done.TrySetResult(null) : done.TrySetException(e);
                    if (failed && _pages.TryGetValue(key, out var entry) && entry.Bitmap == done.Task) _pages.Remove(key);
                }
            }
        }

        var pieces = new Dictionary<GameMakerTexturePageItem, Bitmap?>();
        foreach (var (item, cut) in cuts) pieces[item] = await cut;
        return pieces;
    }

    // The stored rectangle cut to what the page holds, or null when nothing of it is on the page.
    private static PixelRect? Inside(Piece piece, int width, int height)
    {
        var rect = new PixelRect(piece.X, piece.Y, piece.Width, piece.Height).Intersect(new PixelRect(0, 0, width, height));
        return rect.Width > 0 && rect.Height > 0 ? rect : null;
    }

    private static WriteableBitmap NewBitmap(PixelRect rect) => new(new PixelSize(rect.Width, rect.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);

    private static WriteableBitmap? Cut(GMImage raw, Piece piece)
    {
        if (Inside(piece, raw.Width, raw.Height) is not { } rect) return null;
        var bitmap = NewBitmap(rect);
        var pixels = raw.GetData();
        using var to = bitmap.Lock();
        for (var row = 0; row < rect.Height; row++)
            Marshal.Copy(pixels, ((rect.Y + row) * raw.Width + rect.X) * 4, to.Address + row * to.RowBytes, rect.Width * 4);
        return bitmap;
    }

    private static WriteableBitmap? Cut(WriteableBitmap page, Piece piece)
    {
        if (Inside(piece, page.PixelSize.Width, page.PixelSize.Height) is not { } rect) return null;
        var bitmap = NewBitmap(rect);
        var row = new byte[rect.Width * 4];
        using var from = page.Lock();
        using var to = bitmap.Lock();
        for (var line = 0; line < rect.Height; line++)
        {
            Marshal.Copy(from.Address + (rect.Y + line) * from.RowBytes + rect.X * 4, row, 0, row.Length);
            Marshal.Copy(row, 0, to.Address + line * to.RowBytes, row.Length);
        }

        return bitmap;
    }

    private async Task<Bitmap?> DecodeAsync(GameMakerEmbeddedTexture texture)
    {
        var raw = await Task.Run(() =>
        {
            using (gate?.Read()) return RoomScene.DecodePage(texture);
        });
        var bitmap = RoomScene.ToBitmap(raw);
        if (bitmap is not null)
        {
            BitmapPressure.Track(bitmap, Bytes(bitmap));
            Enforce([texture], Bytes(bitmap)); // the page being added has not completed yet
        }

        return bitmap;
    }

    private static long Bytes(Bitmap bitmap) => (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4;

    // The pieces of the room builds that are still cutting.
    private readonly List<HashSet<object>> _busy = [];

    // Past the budget the least recently asked pages and pieces leave the cache (not disposed: a view may draw one, and a bitmap frees its pixels when it is finalized).
    private void Enforce(HashSet<object> keep, long pending = 0)
    {
        // Only a completed task is read, so Result does not block.
        static long Size(Task<Bitmap?> t) => t.IsCompletedSuccessfully && t.Result is { } b ? Bytes(b) : 0;
        var total = _pages.Sum(p => Size(p.Value.Bitmap)) + pending;
        if (total <= Budget) return;
        foreach (var old in _pages.Where(p => !keep.Contains(p.Key) && !_busy.Any(b => b.Contains(p.Key))).OrderBy(p => p.Value.Stamp).Select(p => p.Key).ToList())
        {
            if (total <= Budget) break;
            total -= Size(_pages[old].Bitmap);
            _pages.Remove(old);
        }
    }
}
