using System.Runtime.CompilerServices;
using G3MLib.DataFile.Models;

namespace G3MStudio.Core.Workspace;

/// <summary>
/// Which frame stands for a sprite where one still picture is shown (Explorer rows, tooltips, Go To, pickers, the object preview). Some sprites have a fully transparent
/// first frame and cannot be told apart, so by default the picture is the first frame that has a visible pixel. The room editor and the exports do not use this.
/// </summary>
public static class SpritePreview
{
    /// <summary>Only this many frames are looked at; a sprite whose first frames are all empty falls back to frame 0.</summary>
    public const int ScanLimit = 64;

    /// <summary>True: the first frame with a pixel of alpha above 0 (the setting's default). False: frame 0.</summary>
    public static bool FirstVisible { get; set; } = true;

    private sealed class Entry(int signature, int index)
    {
        public readonly int Signature = signature, Index = index;
    }

    private static readonly ConditionalWeakTable<GameMakerSprite, Entry> Cache = [];

    /// <summary>The index of the frame to show as the sprite's still picture. Decodes a texture page when the answer is not cached, so call it off the UI thread.</summary>
    public static int FrameOf(GameMakerSprite sprite)
    {
        var count = Math.Min(sprite.Textures.Count, ScanLimit);
        if (!FirstVisible || sprite.Textures.Count < 2) return 0;
        // A frame edit makes a new item, rectangle or page image, so the fingerprint of the scanned frames tells a stale entry.
        var hash = new HashCode();
        hash.Add(sprite.Textures.Count);
        for (var i = 0; i < count; i++)
        {
            var item = sprite.Textures[i]?.Texture;
            hash.Add(item is null ? 0 : RuntimeHelpers.GetHashCode(item));
            if (item is null) continue;
            hash.Add((item.SourceX, item.SourceY, item.SourceWidth, item.SourceHeight));
            hash.Add(item.TexturePage?.TextureData?.Image is { } image ? RuntimeHelpers.GetHashCode(image) : 0);
        }

        var signature = hash.ToHashCode();
        if (Cache.TryGetValue(sprite, out var known) && known.Signature == signature) return known.Index;
        var found = 0;
        for (var i = 0; i < count; i++)
            if (HasVisiblePixel(sprite.Textures[i]?.Texture))
            {
                found = i;
                break;
            }

        Cache.AddOrUpdate(sprite, new Entry(signature, found));
        return found;
    }

    /// <summary>The page item of <see cref="FrameOf"/>, or null when the sprite has no frames.</summary>
    public static GameMakerTexturePageItem? ItemOf(GameMakerSprite sprite) => sprite.Textures.Count == 0 ? null : sprite.Textures[FrameOf(sprite)].Texture;

    // The part of the item that lies on its page, read in the decoded page; a frame with no page picture counts as empty.
    private static bool HasVisiblePixel(GameMakerTexturePageItem? item)
    {
        if (item?.TexturePage?.TextureData?.Image is not { } stored) return false;
        var raw = PagePixels.Decode(stored);
        var (x0, y0) = (Math.Max(0, (int)item.SourceX), Math.Max(0, (int)item.SourceY));
        var (x1, y1) = (Math.Min(raw.Width, item.SourceX + item.SourceWidth), Math.Min(raw.Height, item.SourceY + item.SourceHeight));
        if (x1 <= x0 || y1 <= y0) return false;
        var bgra = raw.GetRawImageData();
        for (var y = y0; y < y1; y++)
        {
            var row = bgra.Slice((y * raw.Width + x0) * 4, (x1 - x0) * 4);
            for (var i = 3; i < row.Length; i += 4)
                if (row[i] != 0) return true;
        }

        return false;
    }
}
