using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.Util;
using ImageMagick;
using SkiaSharp;

namespace G3MStudio.Core.Workspace;

#pragma warning disable CA1001, CA2000 // the images belong to the page, which the model disposes; a prepared drawing is disposed when it is applied or replaced
public sealed partial class FontReplaceCommand
{
    // The glyph list the font had before a replace with every character of the file, its range, and the list that replace made (kept for redo).
    private GameMakerPointerList<GameMakerFont.Glyph>? _oldGlyphs;
    private (ushort Start, uint End) _oldRange;
    private GameMakerPointerList<GameMakerFont.Glyph>? _newGlyphs;
    private IReadOnlyList<ushort>? _coverage;

    // The characters to draw: every one the file has, or the ones the font holds (also when the file's character map could not be read).
    private IReadOnlyList<ushort> Characters(GameMakerFont target)
    {
        if (allCharacters && (_coverage ??= FontCoverage.Characters(fontFile)).Count > 0) return _coverage;
        return [.. target.Glyphs.Select(g => g.Character)];
    }

    private static State Capture(GameMakerFont f)
    {
        var item = f.Texture ?? throw new InvalidOperationException("The font has no texture.");
        return new State(item.TexturePage.TextureData.Image, (item.SourceWidth, item.SourceHeight, item.TargetWidth, item.TargetHeight, item.BoundingWidth, item.BoundingHeight),
            (item.TexturePage.TextureWidth, item.TexturePage.TextureHeight), f.EmSize, f.Ascender, f.LineHeight,
            [.. f.Glyphs.Select(g => new GlyphRect(g.SourceX, g.SourceY, g.SourceWidth, g.SourceHeight, g.Shift, g.Offset))]);
    }

    private static void Put(GameMakerFont f, State state)
    {
        f.Texture.TexturePage.TextureData.Image = state.Image;
        (f.Texture.TexturePage.TextureWidth, f.Texture.TexturePage.TextureHeight) = state.Page;
        var item = f.Texture;
        (item.SourceWidth, item.SourceHeight, item.TargetWidth, item.TargetHeight, item.BoundingWidth, item.BoundingHeight) = state.Item;
        (f.EmSize, f.Ascender, f.LineHeight) = (state.EmSize, state.Ascender, state.LineHeight);
        foreach (var (glyph, r) in f.Glyphs.Zip(state.Glyphs)) (glyph.SourceX, glyph.SourceY, glyph.SourceWidth, glyph.SourceHeight, glyph.Shift, glyph.Offset) = (r.X, r.Y, r.Width, r.Height, r.Shift, r.Offset);
    }
    public override void Apply(GameMakerData data)
    {
        var target = Find(data);
        _before ??= Capture(target);
        if (_after is not null)
        {
            if (_grown is not null)
            {
                // a redo of a grown sheet: the same item and page, which later edits point at
                SpriteTemplate.PutBack(data, _grown);
                (_old, target.Texture) = (target.Texture, _grown);
            }

            try
            {
                TakeAllCharacters(target);
                Put(target, _after);
            }
            catch when (_grown is not null && _old is not null)
            {
                // a failed redo records nothing in the history, so the font gets its sheet back
                target.Texture = _old;
                SpriteTemplate.RemoveItem(data, _grown);
                throw;
            }

            return;
        }

        var item = target.Texture;
        // A glyph added or removed since Prepare makes the drawing stale: it is made again.
        Drawing ready;
        // A grown page prepared for the sheet alone is stale too when another picture joined the page since.
        if (_prepared is { } prepared && prepared.Rects.Count == Characters(target).Count && (prepared.OwnPage is null || OwnsPage(data, item)))
        {
            ready = prepared;
        }
        else
        {
            _prepared?.Atlas.Dispose();
            ready = Draw(data, target, false);
        }

        _prepared = null;
        TakeAllCharacters(target); // after the drawing, which can fail, so a failed edit leaves the font as it was
        var (atlas, rects, ascender, lineHeight, replace, grown, own) = ready;
        using (atlas)
        {
            try
            {
                if (own is not null)
                {
                    (item.TexturePage.TextureData.Image, item.TexturePage.TextureWidth, item.TexturePage.TextureHeight) = (own, own.Width, own.Height);
                    Resize(item, ((ushort)atlas.Width, (ushort)atlas.Height));
                }
                else if (grown) (_old, target.Texture) = (item, _grown = SpriteTemplate.AddItem(data, atlas, item.TexturePage));
                else if (replace is null) item.ReplaceTexture(atlas);
                else replace.Commit();
            }
            catch (InvalidOperationException) when (replace is not null)
            {
                // The page changed (another edit of the same texture page) since Prepare: the glyph cells are still right, so the page is composed again.
                item.ReplaceTexture(atlas);
            }
        }

        foreach (var (glyph, r) in target.Glyphs.Zip(rects)) (glyph.SourceX, glyph.SourceY, glyph.SourceWidth, glyph.SourceHeight, glyph.Shift, glyph.Offset) = (r.X, r.Y, r.Width, r.Height, r.Shift, r.Offset);
        (target.Ascender, target.LineHeight) = (ascender, target.LineHeight == 0 ? 0 : lineHeight);
        _after = Capture(target);
    }
    // With allCharacters, the font gets one glyph for every character of the file (the same glyph objects on redo).
    private void TakeAllCharacters(GameMakerFont target)
    {
        if (!allCharacters || Characters(target) != _coverage) return;
        (_oldGlyphs, _oldRange) = (target.Glyphs, (target.RangeStart, target.RangeEnd));
        _newGlyphs ??= [.. _coverage.Select(c => new GameMakerFont.Glyph { Character = c })];
        (target.Glyphs, target.RangeStart, target.RangeEnd) = (_newGlyphs, _coverage[0], _coverage[^1]);
    }

    private static void Resize(GameMakerTexturePageItem item, (ushort Width, ushort Height) size) =>
        (item.SourceWidth, item.SourceHeight, item.TargetWidth, item.TargetHeight, item.BoundingWidth, item.BoundingHeight) = (size.Width, size.Height, size.Width, size.Height, size.Width, size.Height);

    // The font's sheet is all its page holds (a page made for it, such as the sheet of a new font), so a bigger sheet can take the page's place.
    private static bool OwnsPage(GameMakerData data, GameMakerTexturePageItem item) =>
        item is { SourceX: 0, SourceY: 0, TexturePage: { TextureExternal: false } page } && data.TexturePageItems.Count(i => i?.TexturePage == page) == 1;

    // The page at the atlas size rounded up to powers of two, in the page's own picture format.
    private static GMImage PageFor(MagickImage atlas, GameMakerEmbeddedTexture page)
    {
        static uint Side(uint n) => Math.Max(64u, System.Numerics.BitOperations.RoundUpToPowerOf2(n));
        using var canvas = new MagickImage(MagickColors.Transparent, Side(atlas.Width), Side(atlas.Height));
        canvas.Composite(atlas, 0, 0, CompositeOperator.Copy);
        return SpriteTemplate.PageImage(canvas, page.TextureData.Image.Format);
    }

    /// <summary>The largest side of a grown sheet; GameMaker's texture pages go up to 8192.</summary>
    public const int MaxSheetSide = 8192;

    // Packs cells of the given widths and one height in rows of the given width; the height the rows take, with the one pixel border.
    private static (List<(int X, int Y)> At, int Height) Pack(List<int> widths, int cellHeight, int width)
    {
        var at = new List<(int X, int Y)>(widths.Count);
        int x = 1, y = 1;
        foreach (var w in widths)
        {
            if (x + w + 1 > width && x > 1) (x, y) = (1, y + cellHeight + 1);
            at.Add((x, y));
            x += w + 1;
        }

        return (at, widths.Count == 0 ? 1 : y + cellHeight + 1);
    }

    // The atlas is the region's size when the glyphs fit it; otherwise a bigger one, widened in steps of two until the rows are no taller than wide.
    // Skia draws the glyphs: a font with every character of a large file has thousands, and one ImageMagick text call takes milliseconds each.
    private (MagickImage Atlas, List<GlyphRect> Rects, uint Ascender, uint LineHeight) Render(GameMakerFont target, IReadOnlyList<ushort> characters, int regionWidth, int regionHeight)
    {
        using var bytes = SKData.CreateCopy(FontFile);
        using var typeface = SKTypeface.FromData(bytes) ?? throw new InvalidDataException("The font could not be read.");
        var size = Math.Max(1, target.EmSize);
        var spread = (int)Math.Min(target.SDFSpread, 64);
        var pad = spread; // an SDF glyph keeps the spread around it, as the cells of a sheet made by the IDE do
        using var font = new SKFont(typeface, size) { Edging = SKFontEdging.Antialias, Subpixel = false, Hinting = SKFontHinting.Normal };
        // Every glyph of a GameMaker font has the same cell height and the same baseline in it; the runtime draws a cell from the top of the line.
        var ascent = Math.Ceiling(-font.Metrics.Ascent);
        var lineHeight = Math.Ceiling(-font.Metrics.Ascent + font.Metrics.Descent);
        var h = (int)lineHeight + 2 * pad;
        var cells = characters.Select(c =>
        {
            var text = ((char)(c == 0 ? ' ' : c)).ToString();
            var advance = font.MeasureText(text);
            return (Text: text, Width: Math.Max(1, (int)Math.Ceiling(advance)) + 2 * pad, Advance: (double)advance);
        }).ToList();
        var widths = cells.Select(c => c.Width).ToList();
        var (width, height) = (Math.Max(regionWidth, 1), Math.Max(regionHeight, 1));
        var (at, used) = Pack(widths, h, width);
        if (used > height || widths.Any(w => w + 2 > width))
        {
            width = Math.Max(64, (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(width, widths.DefaultIfEmpty(0).Max() + 2)));
            for ((at, used) = Pack(widths, h, width); used > width && width < MaxSheetSide; (at, used) = Pack(widths, h, width)) width *= 2;
            height = used;
            if (width > MaxSheetSide || height > MaxSheetSide) throw new InvalidOperationException($"The glyphs need a sheet larger than {MaxSheetSide} pixels at this size. Make the size smaller in the property list or remove glyphs.");
        }

        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        bitmap.Erase(SKColors.Transparent);
        using (var canvas = new SKCanvas(bitmap))
        using (var paint = new SKPaint { Color = SKColors.White, IsAntialias = true })
        {
            foreach (var ((text, w, _), (x, y)) in cells.Zip(at))
            {
                canvas.Save();
                canvas.ClipRect(SKRect.Create(x, y, w, h)); // a glyph that reaches past its advance is cut at its cell, as GameMaker cuts it
                canvas.DrawText(text, x + pad, y + pad + (float)ascent, SKTextAlign.Left, font, paint);
                canvas.Restore();
            }
        }

        var rgba = bitmap.Bytes;
        // White drawn premultiplied is (a, a, a, a); the sheet keeps white with the coverage in the alpha.
        for (var i = 0; i < rgba.Length; i += 4) rgba[i] = rgba[i + 1] = rgba[i + 2] = rgba[i + 3] == 0 ? (byte)0 : (byte)255;
        if (spread > 0)
            foreach (var (cell, place) in cells.Zip(at)) ToDistanceField(rgba, width, place, (cell.Width, h), spread);

        var atlas = new MagickImage();
        atlas.ReadPixels(rgba, new PixelReadSettings((uint)width, (uint)height, StorageType.Char, PixelMapping.RGBA));
        var rects = cells.Zip(at, (c, p) => new GlyphRect((ushort)p.X, (ushort)p.Y, (ushort)c.Width, (ushort)h, (short)Math.Round(c.Advance, MidpointRounding.AwayFromZero), (short)-pad)).ToList();
        return (atlas, rects, (uint)ascent, (uint)lineHeight);
    }

    /// <summary>A cell as GameMaker's SDF sheets hold it: white, with the signed distance in the alpha (see <see cref="SdfEncoder"/>).</summary>
    private static void ToDistanceField(byte[] rgba, int stride, (int X, int Y) at, (int Width, int Height) cell, int spread)
    {
        var coverage = new byte[cell.Width * cell.Height];
        for (var y = 0; y < cell.Height; y++)
            for (var x = 0; x < cell.Width; x++) coverage[y * cell.Width + x] = rgba[((at.Y + y) * stride + at.X + x) * 4 + 3];
        var distance = SdfEncoder.Encode(coverage, cell.Width, cell.Height, spread);
        for (var y = 0; y < cell.Height; y++)
            for (var x = 0; x < cell.Width; x++)
            {
                var p = ((at.Y + y) * stride + at.X + x) * 4;
                (rgba[p], rgba[p + 1], rgba[p + 2], rgba[p + 3]) = (255, 255, 255, distance[y * cell.Width + x]);
            }
    }
}
