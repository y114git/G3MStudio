using G3MLib.DataFile;

namespace G3MStudio.Core.Workspace;

/// <summary>
/// Where the pictures of a sprite's frames go on its canvas when they are not the sprite's full size. A frame exported trimmed (without padding) holds only its drawn part;
/// its offset is in the sprite's .json of an export (textureFrames), or in the frame of the sprite of that name it was exported from.
/// </summary>
public sealed partial record FramePlacement(int Width, int Height, IReadOnlyList<(int X, int Y)> Offsets)
{
    /// <summary>Each picture on a clear canvas of the full size, at its offset.</summary>
    public List<PixelBuffer> Apply(IReadOnlyList<PixelBuffer> pictures)
    {
        if (pictures.Count != Offsets.Count) throw new InvalidDataException($"{pictures.Count} pictures were read, but {Offsets.Count} were placed.");
        return [.. pictures.Select((picture, i) =>
        {
            var canvas = new PixelBuffer(Width, Height);
            canvas.Place(picture, Offsets[i].X, Offsets[i].Y, blend: false);
            return canvas;
        })];
    }

    /// <summary>
    /// The placement of pictures of these sizes (one per frame, in order): from the .json of an export first, then from the frames of the sprite of that name.
    /// <paramref name="readBack"/> is false for pictures that cannot be frames read out of the sprite of that name.
    /// No placement when the pictures all have one size and nothing says they are trimmed (they are the frames at that size). A refusal when the sizes differ
    /// and nothing says where each picture goes, or a picture does not fit the canvas at its recorded offset.
    /// </summary>
    public static (FramePlacement? Placement, string? Refusal) For(GameMakerData data, string sprite, string? json, IReadOnlyList<(int Width, int Height)> sizes, bool readBack = true)
    {
        if (sizes.Count == 0) return (null, null);
        if (FromJson(json, sizes) is { } recorded) return Fits(recorded, sizes, sprite);
        if (readBack && FromSprite(data, sprite, sizes) is { } held) return (held, null);
        if (sizes.All(s => s == sizes[0])) return (null, null);
        var shown = string.Join(", ", sizes.Distinct().Take(3).Select(s => $"{s.Width}x{s.Height}"));
        return (null, $"The frames of {sprite} differ in size ({shown}) and nothing records where each one goes. Export them at full size (Sprite > Export Frames to a Folder..., Full sprite size), or keep {sprite}.json of the export next to them.");
    }
}
