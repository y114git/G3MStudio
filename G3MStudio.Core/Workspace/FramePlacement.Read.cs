using System.Text.Json.Nodes;
using G3MLib.DataFile;

namespace G3MStudio.Core.Workspace;

// Where the offsets of trimmed frames come from: the .json of an export, or the sprite the frames were read out of.
public sealed partial record FramePlacement
{
    // The offsets G3MLib writes for every frame of an exported sprite: textureFrames[i].targetX and targetY on a canvas of width by height.
    private static FramePlacement? FromJson(string? json, IReadOnlyList<(int Width, int Height)> sizes)
    {
        if (json is null || !File.Exists(json)) return null;
        JsonObject? root;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(json)) as JsonObject;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (root?["textureFrames"] is not JsonArray frames || frames.Count != sizes.Count || Number(root["width"]) is not { } width || Number(root["height"]) is not { } height) return null;
        var offsets = new List<(int X, int Y)>();
        foreach (var (node, size) in frames.Zip(sizes))
        {
            if (node is not JsonObject frame || (frame["isNull"] is JsonValue flag && flag.TryGetValue<bool>(out var isNull) && isNull)) return null;
            // A picture of the full size was exported with padding: it already holds its offset.
            offsets.Add(size == (width, height) ? (0, 0) : (Number(frame["targetX"]) ?? 0, Number(frame["targetY"]) ?? 0));
        }

        return Trivial(width, height, offsets, sizes) ? null : new FramePlacement(width, height, offsets);
    }

    // A picture of the size of the frame it replaces is that frame's drawn part, read back to its place; one of the sprite's size is the whole frame.
    private static FramePlacement? FromSprite(GameMakerData data, string sprite, IReadOnlyList<(int Width, int Height)> sizes)
    {
        if (data.Sprites.FirstOrDefault(s => s?.Name?.Content == sprite) is not { } held || held.Textures.Count != sizes.Count) return null;
        var (width, height) = FramePicture.FullCanvas(held);
        var offsets = new List<(int X, int Y)>();
        foreach (var (entry, size) in held.Textures.Zip(sizes))
        {
            if (entry?.Texture is not { } item) return null;
            if (size == (width, height)) offsets.Add((0, 0));
            else if (size == (item.TargetWidth, item.TargetHeight)) offsets.Add((item.TargetX, item.TargetY));
            else return null;
        }

        return Trivial(width, height, offsets, sizes) ? null : new FramePlacement(width, height, offsets);
    }

    // Every picture already fills the canvas: nothing to place.
    private static bool Trivial(int width, int height, List<(int X, int Y)> offsets, IReadOnlyList<(int Width, int Height)> sizes) =>
        offsets.All(o => o == (0, 0)) && sizes.All(s => s == (width, height));

    private static (FramePlacement?, string?) Fits(FramePlacement placement, IReadOnlyList<(int Width, int Height)> sizes, string sprite)
    {
        for (var i = 0; i < sizes.Count; i++)
        {
            var (x, y) = placement.Offsets[i];
            if (x + sizes[i].Width > placement.Width || y + sizes[i].Height > placement.Height)
                return (null, $"Frame {i} of {sprite} is {sizes[i].Width}x{sizes[i].Height} at {x},{y} and does not fit the {placement.Width}x{placement.Height} sprite its .json records. Make the picture smaller, or delete textureFrames from the .json to take the pictures as they are.");
        }

        return (placement, null);
    }

    private static int? Number(JsonNode? node) => node is JsonValue value && value.TryGetValue<long>(out var n) && n is >= 0 and <= ushort.MaxValue ? (int)n : null;
}
