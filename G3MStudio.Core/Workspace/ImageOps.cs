using System.Globalization;
using System.IO.Compression;

namespace G3MStudio.Core.Workspace;

/// <summary>The picture being edited and the selection on it (null: nothing selected, so tools reach every pixel).</summary>
public sealed class ImageState(PixelBuffer picture, PixelSelection? selection = null)
{
    public PixelBuffer Picture { get; set; } = picture;

    public PixelSelection? Selection { get; set; } = selection;
}

/// <summary>One edit of the image editor as text, so the journal can replay it: a kind and its arguments, joined with ';'.</summary>
public sealed record ImageOp(string Kind, params string[] Parts)
{
    public override string ToString() => string.Join(';', [Kind, .. Parts]);

    public static ImageOp Parse(string line) => line.Split(';') is [var kind, .. var parts] ? new ImageOp(kind, parts) : throw new InvalidDataException("An image edit is empty.");

    public static string Format(IEnumerable<(int X, int Y)> points) => string.Join(' ', points.Select(p => $"{p.X.ToString(CultureInfo.InvariantCulture)},{p.Y.ToString(CultureInfo.InvariantCulture)}"));

    public static string Format(Rgba? colour) => colour?.ToString() ?? "-";

    public static string Format(int number) => number.ToString(CultureInfo.InvariantCulture);

    public static string Format(double number) => number.ToString("R", CultureInfo.InvariantCulture);

    internal int Int(int index) => int.Parse(Parts[index], CultureInfo.InvariantCulture);

    internal double Number(int index) => double.Parse(Parts[index], CultureInfo.InvariantCulture);

    internal Rgba? Colour(int index) => Parts[index] == "-" ? null : Rgba.Parse(Parts[index]) ?? throw new InvalidDataException($"'{Parts[index]}' is not a colour.");

    internal Rgba RequiredColour(int index) => Colour(index) ?? throw new InvalidDataException("A colour is needed.");

    internal List<(int X, int Y)> Points(int index) => [.. Parts[index].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split(',')).Select(p => (int.Parse(p[0], CultureInfo.InvariantCulture), int.Parse(p[1], CultureInfo.InvariantCulture)))];

    internal BrushShape Shape(int index) => Parts[index] == "1" ? BrushShape.Round : BrushShape.Square;
}

/// <summary>Runs <see cref="ImageOp"/>s on an <see cref="ImageState"/>. The live editor and the journal replay both go through here, so they give the same pixels.</summary>
public static class ImageOps
{
    public const string Stroke = "stroke", Rect = "rect", Ellipse = "ellipse", Polygon = "polygon", Curve = "curve", Fill = "fill", Replace = "replace", Remove = "remove",
        FillSelection = "fillsel", StrokeSelection = "strokesel", Clear = "clear", Paste = "paste", Move = "move", Flip = "flip", Rotate90 = "rot90", Rotate = "rotate", Scale = "scale",
        Skew = "skew", Resize = "resize", Crop = "crop", Trim = "trim", Invert = "invert", Posterize = "posterize", Adjust = "adjust", Greyscale = "greyscale", Dither = "dither",
        Outline = "outline", Blur = "blur", Smooth = "smooth", Stamp = "stamp", Layer = "layer", FreeTransform = "xform";

    public static void Run(ImageState state, ImageOp op)
    {
        var picture = state.Picture;
        picture.Clip = state.Selection;
        try
        {
            if (!RunDraw(picture, op) && !RunColour(picture, op) && !RunRegion(state, op)) throw new InvalidDataException($"Unknown image edit '{op.Kind}'.");
        }
        finally
        {
            state.Picture.Clip = null;
        }
    }

    private static bool RunDraw(PixelBuffer picture, ImageOp op)
    {
        switch (op.Kind)
        {
            case Stroke: picture.Stroke(op.Points(3), op.Int(0), op.RequiredColour(2), op.Shape(1)); break;
            case Rect: picture.Rectangle(op.Points(3)[0], op.Points(3)[1], op.Colour(0), op.Colour(1), op.Int(2)); break;
            case Ellipse: picture.Ellipse(op.Points(3)[0], op.Points(3)[1], op.Colour(0), op.Colour(1), op.Int(2)); break;
            case Polygon: picture.Polygon(op.Points(4), op.Colour(0), op.Colour(1), op.Int(2), op.Shape(3)); break;
            case Curve: picture.Curve(op.Points(3), op.Int(0), op.RequiredColour(2), op.Shape(1)); break;
            case Fill: picture.Fill(op.Points(1)[0].X, op.Points(1)[0].Y, op.RequiredColour(0), op.Int(2), op.Parts[3] == "1"); break;
            case Replace or Remove: ReplaceColour(picture, op); break;
            case Smooth: picture.Smooth(op.Parts[0], op.Points(4), op.Colour(1), op.Colour(2), op.Number(3), [.. Enumerable.Range(5, Math.Max(0, op.Parts.Length - 5)).Select(op.Points)]); break;
            default: return false;
        }

        return true;
    }

    private static void ReplaceColour(PixelBuffer picture, ImageOp op)
    {
        var (x, y) = op.Points(0)[0];
        if (!picture.Contains(x, y)) return;
        picture.Replace(picture.Get(x, y), op.Kind == Remove ? Rgba.Clear : op.RequiredColour(1), op.Int(op.Kind == Remove ? 1 : 2));
    }

    private static bool RunColour(PixelBuffer picture, ImageOp op)
    {
        switch (op.Kind)
        {
            case Invert: picture.InvertColours(); break;
            case Posterize: picture.Posterize(op.Int(0)); break;
            case Adjust: picture.Adjust(op.Number(0), op.Number(1), op.Number(2), op.Number(3)); break;
            case Greyscale: picture.Greyscale(op.Int(0)); break;
            case Dither: picture.Dither(op.Int(0)); break;
            case Outline: picture.Outline(op.RequiredColour(0)); break;
            case Blur: picture.Blur(op.Int(0)); break;
            default: return false;
        }

        return true;
    }

    private static bool RunRegion(ImageState state, ImageOp op)
    {
        var picture = state.Picture;
        switch (op.Kind)
        {
            case FillSelection when state.Selection is { } selection: picture.Clip = null; picture.FillSelection(selection, op.RequiredColour(0)); break;
            case StrokeSelection when state.Selection is { } selection: picture.Clip = null; picture.FillMask(selection.Border().Expanded(op.Int(1) - 1).Mask, op.RequiredColour(0)); break;
            case FillSelection or StrokeSelection: break;
            case Clear: picture.ClearSelected(state.Selection); break;
            case Paste: PasteStamp(state, op); break;
            case Stamp: StampPixels(state.Picture, op); break;
            case Move: MoveSelected(state, op.Points(0)[0].X, op.Points(0)[0].Y); break;
            case Flip: Transform(state, p => op.Parts[0] == "h" ? p.FlippedHorizontally() : p.FlippedVertically()); break;
            case FreeTransform: Transform(state, p => FreeTransformed(p, op), op.Int(3), op.Int(4)); break;
            case Rotate or Rotate90 or Scale or Skew or Resize or Crop or Trim: WholeOrSelected(state, op); break;
            default: return false;
        }

        return true;
    }

    private const string Packed = "z:";

    /// <summary>The pixels of a paste or a stamp as journal text: deflated, so a screenshot does not become megabytes of base64. The replay also reads the plain base64 of older journals.</summary>
    public static string Pack(byte[] pixels)
    {
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.Fastest, leaveOpen: true)) deflate.Write(pixels);
        return Packed + Convert.ToBase64String(output.ToArray());
    }

    private static byte[] Unpack(string text, int length)
    {
        if (!text.StartsWith(Packed, StringComparison.Ordinal)) return Convert.FromBase64String(text);
        using var input = new MemoryStream(Convert.FromBase64String(text[Packed.Length..]));
        using var deflate = new DeflateStream(input, CompressionMode.Decompress);
        var pixels = new byte[length];
        deflate.ReadExactly(pixels); // a shorter stream throws; anything past the length is never read
        return pixels;
    }

    // Pixels made outside the core (text from the system fonts) travel inside the op, so the replay does not depend on the fonts of the machine.
    private static void StampPixels(PixelBuffer picture, ImageOp op)
    {
        var (x, y) = op.Points(0)[0];
        var (w, h) = op.Points(1)[0];
        picture.Place(new PixelBuffer(w, h, Unpack(op.Parts[2], w * h * 4)), x, y);
        picture.MarkDirty(x, y, x + w - 1, y + h - 1);
    }

    private static void PasteStamp(ImageState state, ImageOp op)
    {
        var (x, y) = op.Points(0)[0];
        var (w, h) = op.Points(1)[0];
        var pixels = new PixelBuffer(w, h, Unpack(op.Parts[2], w * h * 4));
        state.Picture.Clip = null;
        state.Picture.Place(pixels, x, y);
        state.Selection = PixelSelection.Rectangle(state.Picture.Width, state.Picture.Height, x, y, x + w - 1, y + h - 1);
    }

    /// <summary>
    /// A free transform: the lifted pixels get the size (part 0 and 1) and then turn clockwise by part 2 degrees about their centre; that centre moves by part 3 and 4.
    /// "smooth" as part 5 blends the neighbours when the size changes.
    /// </summary>
    public static ImageOp FreeTransformOf(int width, int height, double degrees, int dx, int dy, bool smooth)
    {
        string[] parts = [ImageOp.Format(width), ImageOp.Format(height), ImageOp.Format(degrees), ImageOp.Format(dx), ImageOp.Format(dy)];
        return new(FreeTransform, smooth ? [.. parts, "smooth"] : parts);
    }

    private static PixelBuffer FreeTransformed(PixelBuffer pixels, ImageOp op)
    {
        var (width, height, degrees) = (Math.Max(1, op.Int(0)), Math.Max(1, op.Int(1)), op.Number(2));
        var sized = (width, height) == (pixels.Width, pixels.Height) ? pixels : pixels.Scaled(width, height, op.Parts.Length > 5 && op.Parts[5] == "smooth");
        return degrees % 360 == 0 ? sized : sized.Rotated(degrees);
    }

    // The optional third part of a scale: "smooth" blends the neighbours, anything else (or nothing) keeps hard edges.
    private static bool SmoothScale(ImageOp op) => op.Parts.Length > 2 && op.Parts[2] == "smooth";

    // Size-changing edits: without a selection they change the canvas; with one they change only the selected pixels.
    private static void WholeOrSelected(ImageState state, ImageOp op)
    {
        var picture = state.Picture;
        if (state.Selection is not null && op.Kind is Rotate or Rotate90 or Scale or Skew)
        {
            Transform(state, op.Kind switch
            {
                Rotate => p => p.Rotated(op.Number(0)),
                Rotate90 => p => p.Rotated90(op.Parts[0] == "cw"),
                Scale => p => p.Scaled(op.Int(0), op.Int(1), SmoothScale(op)),
                _ => p => p.SkewedHorizontally(op.Number(0)),
            });
            return;
        }

        state.Picture = op.Kind switch
        {
            Rotate => picture.Rotated(op.Number(0)),
            Rotate90 => picture.Rotated90(op.Parts[0] == "cw"),
            Scale => picture.Scaled(op.Int(0), op.Int(1), SmoothScale(op)),
            Skew => picture.SkewedHorizontally(op.Number(0)),
            Resize => picture.Resized(op.Int(0), op.Int(1), op.Int(2), op.Int(3), op.Parts.Length > 4 ? op.Colour(4) : null),
            Crop => state.Selection?.Bounds() is var (x, y, w, h) ? picture.Cropped(x, y, w, h) : picture,
            _ => picture.Trimmed(),
        };
        state.Selection = null;
    }

    // A move keeps the shape, so the mask only shifts: copied row by row instead of being rebuilt from pixels.
    private static void MoveSelected(ImageState state, int dx, int dy)
    {
        var picture = state.Picture;
        if (picture.Extract(state.Selection) is not var (pixels, box)) return;
        picture.ClearSelected(state.Selection);
        picture.Place(pixels, box.X + dx, box.Y + dy);
        if (state.Selection is not { } old) return;
        var shifted = new PixelSelection(old.Width, old.Height);
        var (from, width) = (Math.Max(0, -dx), old.Width - Math.Abs(dx));
        for (var y = Math.Max(0, -dy); y < Math.Min(old.Height, old.Height - dy) && width > 0; y++)
            old.Mask.AsSpan(y * old.Width + from, width).CopyTo(shifted.Mask.AsSpan((y + dy) * old.Width + from + dx, width));
        state.Selection = shifted;
    }

    /// <summary>
    /// Lifts the selected pixels (all pixels without a selection), changes them with <paramref name="change"/>, and puts the result back around the same centre
    /// moved by the offset. The selection follows. The mask goes through the same change, so it matches the pixels.
    /// </summary>
    private static void Transform(ImageState state, Func<PixelBuffer, PixelBuffer> change, int dx = 0, int dy = 0)
    {
        var picture = state.Picture;
        if (picture.Extract(state.Selection) is not var (pixels, box)) return;
        var mask = PixelBuffer.OpaqueWhere(state.Selection, box);
        picture.ClearSelected(state.Selection);
        var (moved, movedMask) = (change(pixels), change(mask));
        var (ox, oy) = (box.X + (box.Width - moved.Width) / 2 + dx, box.Y + (box.Height - moved.Height) / 2 + dy);
        picture.Place(moved, ox, oy);
        var selection = movedMask.ToSelection(picture.Width, picture.Height, ox, oy);
        state.Selection = state.Selection is null ? null : selection;
    }
}
