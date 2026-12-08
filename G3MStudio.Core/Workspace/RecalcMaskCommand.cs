using System.Globalization;
using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.Util;

namespace G3MStudio.Core.Workspace;

/// <summary>
/// Rebuilds the collision masks of a sprite from the pictures of its frames: a pixel is solid when its alpha is above the tolerance.
/// A sprite keeps as many masks as it had (one per frame, or one shared mask built from the first frame); the old bytes come back on undo.
/// </summary>
/// <param name="sprite">The name of the sprite.</param>
/// <param name="tolerance">The alpha a pixel must be above to be solid.</param>
/// <param name="onlyMisfits">Rebuild only the masks whose size no longer fits the sprite (after a size or margin edit), so an imported mask that still fits is kept.</param>
/// <param name="matchFrames">A sprite with a precise mask per frame first gets one mask a frame again (after the frame count changed): extra masks go, new ones are built.</param>
public sealed class RecalcMaskCommand(string sprite, int tolerance = 0, bool onlyMisfits = false, bool matchFrames = false) : EditCommand
{
    public const string Name = "recalcMask";

    private (byte[]? Data, int Width, int Height)[] _old = []; // a new frame size changes the mask size too
    private GameMakerSprite.MaskEntry[] _list = [];

    public override string Kind => Name;

    public override string Editor => "sprites";

    public override IReadOnlyDictionary<string, string> Args { get; } = new Dictionary<string, string> { ["sprite"] = sprite, ["tolerance"] = tolerance.ToString(CultureInfo.InvariantCulture) }
        .Concat(onlyMisfits ? [new KeyValuePair<string, string>("misfits", "true")] : [])
        .Concat(matchFrames ? [new KeyValuePair<string, string>("frames", "true")] : []).ToDictionary();

    public override IReadOnlyList<ProjectTouch>? Touches { get; } = [new("Sprites", sprite)];

    public static RecalcMaskCommand FromArgs(IReadOnlyDictionary<string, string> a) => new(a["sprite"], int.Parse(a["tolerance"], CultureInfo.InvariantCulture), a.ContainsKey("misfits"), a.ContainsKey("frames"));

    /// <summary>True when the sprite keeps a precise mask for each frame: the file marks it only by holding more than one mask.</summary>
    public static bool PerFrame(GameMakerSprite sprite) => sprite.SepMasks == GameMakerSprite.SepMaskType.Precise && sprite.CollisionMasks.Count > 1;

    /// <summary>The mask bytes for one frame: rows of (width + 7) / 8 bytes, the leftmost pixel in the top bit. The mask starts at <paramref name="corner"/> of the sprite.</summary>
    public static byte[] BuildMask(GameMakerTexturePageItem? frame, GMImage? page, int width, int height, int tolerance, (int X, int Y) corner = default)
    {
        var (left, top) = corner;
        var stride = (width + 7) / 8;
        var mask = new byte[stride * height];
        if (frame is null || page is null) return mask;
        var pixels = page.GetData();
        for (var y = 0; y < height; y++)
        {
            var py = y + top - frame.TargetY + frame.SourceY;
            if (y + top < frame.TargetY || y + top >= frame.TargetY + frame.SourceHeight) continue;
            for (var x = 0; x < width; x++)
            {
                if (x + left < frame.TargetX || x + left >= frame.TargetX + frame.SourceWidth) continue;
                var px = x + left - frame.TargetX + frame.SourceX;
                if (pixels[((py * page.Width) + px) * 4 + 3] > tolerance) mask[(y * stride) + (x / 8)] |= (byte)(0x80 >> (x % 8));
            }
        }

        return mask;
    }

    public override void Apply(GameMakerData data)
    {
        var target = data.Sprites.FirstOrDefault(s => s?.Name?.Content == sprite) ?? throw new InvalidOperationException($"Sprite '{sprite}' does not exist.");
        _list = [.. target.CollisionMasks];
        _old = [.. target.CollisionMasks.Select(m => (m?.Data, m?.Width ?? 0, m?.Height ?? 0))];
        if (matchFrames && PerFrame(target) && target.Textures.Count > 0)
        {
            while (target.CollisionMasks.Count > target.Textures.Count) target.CollisionMasks.RemoveAt(target.CollisionMasks.Count - 1);
            while (target.CollisionMasks.Count < target.Textures.Count) target.CollisionMasks.Add(new GameMakerSprite.MaskEntry([], 0, 0)); // sized and built below
        }

        var raw = new Dictionary<GameMakerEmbeddedTexture, GMImage?>();
        for (var i = 0; i < target.CollisionMasks.Count; i++)
        {
            var entry = target.CollisionMasks[i];
            if (entry is null) continue; // an empty slot has no mask to fit
            using var shape = target.NewMaskEntry(data);
            if (onlyMisfits && entry.Width == shape.Width && entry.Height == shape.Height && entry.Data?.Length == (shape.Width + 7) / 8 * shape.Height) continue;
            var frame = target.Textures.ElementAtOrDefault(Math.Min(i, Math.Max(0, target.Textures.Count - 1)))?.Texture;
            GMImage? page = null;
            if (frame?.TexturePage is { } texture && !raw.TryGetValue(texture, out page))
                raw[texture] = page = texture.TextureData?.Image is { Width: > 1 } image ? PagePixels.Decode(image) : null;
            (entry.Width, entry.Height) = (shape.Width, shape.Height);
            // From 2024.6 the mask covers only the box; before that it covers the whole picture
            var (left, top) = data.IsVersionAtLeast(2024, 6) ? (target.MarginLeft, target.MarginTop) : (0, 0);
            entry.Data = BuildMask(frame, page, shape.Width, shape.Height, tolerance, (left, top));
        }
    }

    public override void Revert(GameMakerData data)
    {
        var target = data.Sprites.FirstOrDefault(s => s?.Name?.Content == sprite) ?? throw new InvalidOperationException($"Sprite '{sprite}' does not exist.");
        if (_list.Length != target.CollisionMasks.Count || !_list.SequenceEqual(target.CollisionMasks))
        {
            target.CollisionMasks.Clear();
            foreach (var mask in _list) target.CollisionMasks.Add(mask);
        }

        foreach (var (old, mask) in _old.Zip(target.CollisionMasks))
            if (mask is not null && old.Data is { } bytes) (mask.Data, mask.Width, mask.Height) = (bytes, old.Width, old.Height);
    }
}
