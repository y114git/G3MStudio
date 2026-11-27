using System.Globalization;
using G3MLib.DataFile;
using G3MLib.DataFile.Models;

namespace G3MStudio.Core.Workspace;

public sealed partial class SpriteFromAreaCommand
{
    private static int Int(string text) => int.Parse(text, CultureInfo.InvariantCulture);

    /// <summary>The page item that already shows exactly this rectangle of the page, or null.</summary>
    public static GameMakerTexturePageItem? Existing(GameMakerData data, GameMakerEmbeddedTexture texture, int x, int y, int w, int h) =>
        data.TexturePageItems.FirstOrDefault(i => ReferenceEquals(i.TexturePage, texture) && i.SourceX == x && i.SourceY == y && i.SourceWidth == w && i.SourceHeight == h
            && i.TargetX == 0 && i.TargetY == 0 && i.TargetWidth == w && i.TargetHeight == h && i.BoundingWidth == w && i.BoundingHeight == h);

    /// <summary>Why the rectangle cannot be used, or null: it must lie inside the page and be at least one pixel.</summary>
    public static string? Problem(GameMakerEmbeddedTexture texture, int x, int y, int w, int h)
    {
        var (pw, ph) = (texture.TextureData?.Image is { } image ? (image.Width, image.Height) : (texture.TextureWidth, texture.TextureHeight));
        return w < 1 || h < 1 || x < 0 || y < 0 || (long)x + w > Math.Min(pw, ushort.MaxValue) || (long)y + h > Math.Min(ph, ushort.MaxValue) ? $"The area {x}, {y}, {w} by {h} is not inside the {pw} by {ph} page." : null;
    }

    private static GameMakerTexturePageItem NewItem(GameMakerEmbeddedTexture texture, int x, int y, int w, int h) => new()
    {
        TexturePage = texture,
        SourceX = (ushort)x,
        SourceY = (ushort)y,
        SourceWidth = (ushort)w,
        SourceHeight = (ushort)h,
        TargetX = 0,
        TargetY = 0,
        TargetWidth = (ushort)w,
        TargetHeight = (ushort)h,
        BoundingWidth = (ushort)w,
        BoundingHeight = (ushort)h,
    };
}
