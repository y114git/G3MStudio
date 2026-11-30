using Avalonia.Media.Imaging;
using G3MLib.DataFile.Models;

namespace G3MStudio.Rooms;

public sealed partial class TextureBitmaps
{
    /// <summary>Drops the decoded page and the pieces cut from it so the next ask decodes it again, after its picture changed. Not disposed: an open view may still draw it; the bitmap frees its pixels when it is finalized.</summary>
    public void Forget(GameMakerEmbeddedTexture texture)
    {
        if (_pages.Remove(texture, out var page)) Retire(texture, page.Bitmap);
        // Pieces are small and not retired: one that leaves the cache is freed when it is finalized.
        foreach (var piece in _pages.Keys.OfType<Piece>().Where(p => p.Item.TexturePage == texture).ToList()) _pages.Remove(piece);
    }

    private void Retire(GameMakerEmbeddedTexture texture, Task<Bitmap?> bitmap)
    {
        _retired.RemoveAll(r => r.Texture == texture);
        _retired.Add((texture, bitmap));
    }

    /// <summary>
    /// Forgets the decoded pages so they can be collected and decoded again when asked for. They are not disposed here: an open view may still draw one,
    /// and the bitmap frees its pixels when it is finalized.
    /// </summary>
    public void Trim() => _pages.Clear();

    /// <summary>How many decoded pages and pieces the cache holds.</summary>
    public int Cached => _pages.Count;

    public void Dispose()
    {
        // An open view (a closing tab) may be drawn once more: the bitmaps are freed after the pending render passes.
        DeferredDispose.Release(_pages.Values.Select(p => p.Bitmap).Concat(_retired.Select(r => r.Bitmap)).Select(Done));
        _pages.Clear();
        _retired.Clear();
    }

    // The task has completed here, so Result does not block.
    private static Bitmap? Done(Task<Bitmap?> page) => page.IsCompletedSuccessfully ? page.Result : null;
}
