using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using G3MLib.DataFile.Models;

namespace G3MStudio.Core.Workspace;

/// <summary>
/// Writes a font of the game as files other programs read: a TrueType font whose outlines trace the glyph pixels, so it draws exactly as the game
/// does at its line height, or a BMFont description of the glyph sheet to sit beside the sheet as a PNG.
/// </summary>
public static class FontFileExport
{
    // A pixel at least half opaque is part of a glyph's outline.
    private const byte Ink = 128;

    private sealed record Shape(GameMakerFont.Glyph Glyph, List<(int X0, int Y0, int X1, int Y1)> Rects)
    {
        public ushort Character => Glyph.Character;
    }

    /// <summary>A TrueType font of <paramref name="font"/>, its glyphs read from <paramref name="sheet"/> (the font's texture item).</summary>
    public static byte[] TrueType(GameMakerFont font, PixelBuffer sheet)
    {
        var height = Math.Max(1, font.Glyphs.Select(g => (int)g.SourceHeight).DefaultIfEmpty(1).Max());
        var ascent = font.Ascender > 0 && font.Ascender <= height ? (int)font.Ascender : (int)Math.Round(height * 0.8);
        // Font units per pixel: the em is the line height, about 1024 units, but every coordinate of a wide glyph must still fit in 16 bits.
        var reach = font.Glyphs.Select(g => Math.Max(Math.Abs(g.Offset) + g.SourceWidth, Math.Abs((int)g.Shift))).Append(height).Max();
        var unit = Math.Max((15 + height) / height, Math.Min(1024 / height, 16000 / reach)); // and an em of at least 16 units, the least the format allows
        var glyphs = font.Glyphs.GroupBy(g => g.Character).Select(g => g.First()).OrderBy(g => g.Character)
            .Select(g => new Shape(g, Trace(g, sheet))).ToList();
        var gid = glyphs.Select((g, i) => (g.Character, Id: i + 1)).ToDictionary(p => p.Character, p => p.Id);

        var glyf = new MemoryStream();
        var loca = new List<int> { 0 };
        var metrics = new List<(int Advance, int Left)> { (height * unit / 2, 0) }; // glyph 0, .notdef, is empty
        var box = (XMin: 0, YMin: 0, XMax: 0, YMax: 0);
        var (maxPoints, maxContours) = (0, 0);
        loca.Add(0);
        foreach (var shape in glyphs)
        {
            var glyph = shape.Glyph;
            var points = shape.Rects.SelectMany(r => new[] { (r.X0, r.Y0), (r.X1, r.Y0), (r.X1, r.Y1), (r.X0, r.Y1) })
                .Select(p => ((glyph.Offset + p.Item1) * unit, (ascent - p.Item2) * unit)).ToList();
            metrics.Add((Math.Max(0, (int)glyph.Shift) * unit, points.Count > 0 ? points.Min(p => p.Item1) : 0));
            if (points.Count > 0)
            {
                var (xMin, yMin, xMax, yMax) = (points.Min(p => p.Item1), points.Min(p => p.Item2), points.Max(p => p.Item1), points.Max(p => p.Item2));
                box = (Math.Min(box.XMin, xMin), Math.Min(box.YMin, yMin), Math.Max(box.XMax, xMax), Math.Max(box.YMax, yMax));
                (maxPoints, maxContours) = (Math.Max(maxPoints, points.Count), Math.Max(maxContours, shape.Rects.Count));
                WriteGlyph(glyf, shape.Rects.Count, (xMin, yMin, xMax, yMax), points);
            }

            loca.Add((int)glyf.Length);
        }

        var count = metrics.Count;
        var upm = height * unit;
        var descent = (height - ascent) * unit;
        var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["OS/2"] = Os2(font, ascent * unit, descent, metrics, glyphs),
            ["cmap"] = Cmap(gid),
            ["glyf"] = glyf.ToArray(),
            ["head"] = Head(upm, box, font),
            ["hhea"] = Hhea(ascent * unit, descent, metrics, box),
            ["hmtx"] = [.. metrics.SelectMany(m => Bytes(w => { w.U16(m.Advance); w.I16(m.Left); }))],
            ["loca"] = [.. loca.SelectMany(o => Bytes(w => w.U32(o)))],
            ["maxp"] = Bytes(w => { w.U32(0x00010000); w.U16(count); w.U16(maxPoints); w.U16(maxContours); w.U16(0); w.U16(0); w.U16(2); for (var i = 0; i < 8; i++) w.U16(0); }),
            ["name"] = Name(font),
            ["post"] = Bytes(w => { w.U32(0x00030000); w.U32(0); w.I16(-unit); w.I16(unit); for (var i = 0; i < 5; i++) w.U32(0); }),
        };
        if (Kern(font, gid, unit) is { } kern) tables["kern"] = kern;
        return Assemble(tables);
    }

    /// <summary>A BMFont text description (.fnt) of <paramref name="font"/>, whose sheet is the PNG <paramref name="pageFile"/> next to it.</summary>
    public static string BmFont(GameMakerFont font, int sheetWidth, int sheetHeight, string pageFile)
    {
        var height = Math.Max(1, font.Glyphs.Select(g => (int)g.SourceHeight).DefaultIfEmpty(1).Max());
        var ascent = font.Ascender > 0 && font.Ascender <= height ? (int)font.Ascender : (int)Math.Round(height * 0.8);
        var glyphs = font.Glyphs.GroupBy(g => g.Character).Select(g => g.First()).OrderBy(g => g.Character).ToList();
        var name = new string([.. (font.DisplayName?.Content is { Length: > 0 } shown ? shown : font.Name?.Content ?? "font").Where(ch => ch != '"' && !char.IsControl(ch))]);
        var text = new StringBuilder();
        var c = CultureInfo.InvariantCulture;
        text.Append(c, $"info face=\"{name}\" size={height} bold={(font.Bold ? 1 : 0)} italic={(font.Italic ? 1 : 0)} charset=\"\" unicode=1 stretchH=100 smooth={(font.AntiAliasing > 0 ? 1 : 0)} aa=1 padding=0,0,0,0 spacing=0,0\n");
        text.Append(c, $"common lineHeight={height} base={ascent} scaleW={sheetWidth} scaleH={sheetHeight} pages=1 packed=0\n");
        text.Append(c, $"page id=0 file=\"{pageFile}\"\n");
        text.Append(c, $"chars count={glyphs.Count}\n");
        foreach (var g in glyphs)
            text.Append(c, $"char id={g.Character} x={g.SourceX} y={g.SourceY} width={g.SourceWidth} height={g.SourceHeight} xoffset={g.Offset} yoffset=0 xadvance={g.Shift} page=0 chnl=15\n");
        var pairs = glyphs.SelectMany(g => g.Kerning.Select(k => (First: (ushort)k.Character, Second: g.Character, k.ShiftModifier))).Where(p => p.ShiftModifier != 0).ToList();
        if (pairs.Count > 0)
        {
            text.Append(c, $"kernings count={pairs.Count}\n");
            foreach (var (first, second, amount) in pairs) text.Append(c, $"kerning first={first} second={second} amount={amount}\n");
        }

        return text.ToString();
    }

    // The glyph's ink as rectangles: runs of a row, joined with the same run of the rows below.
    private static List<(int X0, int Y0, int X1, int Y1)> Trace(GameMakerFont.Glyph glyph, PixelBuffer sheet)
    {
        var rects = new List<(int, int, int, int)>();
        var open = new Dictionary<(int, int), int>();
        for (var y = 0; y <= glyph.SourceHeight; y++)
        {
            var runs = new HashSet<(int, int)>();
            for (var x = 0; y < glyph.SourceHeight && x < glyph.SourceWidth; x++)
            {
                if (!Inked(sheet, glyph.SourceX + x, glyph.SourceY + y)) continue;
                var start = x;
                while (x + 1 < glyph.SourceWidth && Inked(sheet, glyph.SourceX + x + 1, glyph.SourceY + y)) x++;
                runs.Add((start, x + 1));
            }

            foreach (var run in open.Keys.Where(run => !runs.Contains(run)).ToList())
            {
                rects.Add((run.Item1, open[run], run.Item2, y));
                open.Remove(run);
            }

            foreach (var run in runs) open.TryAdd(run, y);
        }

        return rects;
    }

    private static bool Inked(PixelBuffer sheet, int x, int y) => sheet.Contains(x, y) && sheet.Get(x, y).A >= Ink;

    // A simple glyph: every point on the curve, each coordinate a 16-bit step from the one before.
    private static void WriteGlyph(MemoryStream glyf, int contours, (int XMin, int YMin, int XMax, int YMax) box, List<(int X, int Y)> points)
    {
        glyf.Write(Bytes(w =>
        {
            w.I16(contours);
            w.I16(box.XMin); w.I16(box.YMin); w.I16(box.XMax); w.I16(box.YMax);
            for (var i = 1; i <= contours; i++) w.U16(i * 4 - 1);
            w.U16(0); // no instructions
            w.Raw(Enumerable.Repeat((byte)1, points.Count).ToArray());
            var (x, y) = (0, 0);
            foreach (var (px, _) in points) { w.I16(px - x); x = px; }
            foreach (var (_, py) in points) { w.I16(py - y); y = py; }
        }));
        while (glyf.Length % 4 != 0) glyf.WriteByte(0);
    }

    private static byte[] Head(int upm, (int XMin, int YMin, int XMax, int YMax) box, GameMakerFont font) => Bytes(w =>
    {
        var now = (long)(DateTime.UtcNow - new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        w.U32(0x00010000); w.U32(0x00010000); w.U32(0); w.U32(0x5F0F3CF5);
        w.U16(0x0009); w.U16(upm); w.I64(now); w.I64(now);
        w.I16(box.XMin); w.I16(box.YMin); w.I16(box.XMax); w.I16(box.YMax);
        w.U16((font.Bold ? 1 : 0) | (font.Italic ? 2 : 0)); w.U16(8); w.I16(2); w.I16(1); w.I16(0);
    });

    private static byte[] Hhea(int ascent, int descent, List<(int Advance, int Left)> metrics, (int XMin, int YMin, int XMax, int YMax) box) => Bytes(w =>
    {
        w.U32(0x00010000); w.I16(ascent); w.I16(-descent); w.I16(0);
        w.U16(metrics.Max(m => m.Advance)); w.I16(metrics.Min(m => m.Left)); w.I16(0); w.I16(box.XMax);
        w.I16(1); w.I16(0); w.I16(0); for (var i = 0; i < 4; i++) w.I16(0);
        w.I16(0); w.U16(metrics.Count);
    });

    private static byte[] Os2(GameMakerFont font, int ascent, int descent, List<(int Advance, int Left)> metrics, List<Shape> glyphs) => Bytes(w =>
    {
        var first = glyphs.Count > 0 ? glyphs[0].Character : (ushort)0;
        var last = glyphs.Count > 0 ? glyphs[^1].Character : (ushort)0;
        w.U16(4); w.I16((int)metrics.Where(m => m.Advance > 0).Select(m => m.Advance).DefaultIfEmpty(0).Average());
        w.U16(font.Bold ? 700 : 400); w.U16(5); w.U16(0); // weight, normal width, installable
        for (var i = 0; i < 8; i++) w.I16(0); // sub- and superscript sizes and offsets
        w.I16(ascent / 16); w.I16(ascent / 3); w.I16(0); // strikeout size and position, family class
        for (var i = 0; i < 10; i++) w.U8(0); // PANOSE
        w.U32(1); w.U32(0); w.U32(0); w.U32(0); // Unicode ranges: Basic Latin
        w.Raw("NONE"u8);
        w.U16((font.Italic ? 1 : 0) | (font.Bold ? 0x20 : 0) | (!font.Bold && !font.Italic ? 0x40 : 0) | 0x80);
        w.U16(first); w.U16(last);
        w.I16(ascent); w.I16(-descent); w.I16(0); w.U16(ascent); w.U16(descent);
        w.U32(1); w.U32(0); // Latin 1 code page
        w.I16(0); w.I16(0); w.U16(0); w.U16(32); w.U16(1); // x and cap height unknown, default and break characters, context
    });

    // Windows' BMP map (format 4) in runs of characters whose glyph ids follow each other, then the full map (format 12) for the rest of Unicode.
    private static byte[] Cmap(Dictionary<ushort, int> gid)
    {
        var runs = new List<(int Start, int End, int Id)>();
        foreach (var (character, id) in gid.OrderBy(p => p.Key))
            if (runs.Count > 0 && runs[^1].End + 1 == character && runs[^1].Id + character - runs[^1].Start == id) runs[^1] = runs[^1] with { End = character };
            else runs.Add((character, character, id));
        var segments = runs.Where(r => r.Start < 0xFFFF).Select(r => r with { End = Math.Min(r.End, 0xFFFE) }).Append((Start: 0xFFFF, End: 0xFFFF, Id: 0)).ToList();
        var format4 = Bytes(w =>
        {
            var n = segments.Count;
            var range = 2 * (1 << (int)Math.Log2(n));
            w.U16(4); w.U16(16 + 8 * n); w.U16(0); w.U16(2 * n); w.U16(range); w.U16((int)Math.Log2(range / 2)); w.U16(2 * n - range);
            foreach (var (_, end, _) in segments) w.U16(end);
            w.U16(0);
            foreach (var (start, _, _) in segments) w.U16(start);
            foreach (var (start, _, id) in segments) w.U16(start == 0xFFFF ? 1 : (id - start) & 0xFFFF);
            w.Raw(new byte[2 * segments.Count]); // no idRangeOffset
        });
        var format12 = Bytes(w =>
        {
            w.U16(12); w.U16(0); w.U32(16 + 12 * runs.Count); w.U32(0); w.U32(runs.Count);
            foreach (var (start, end, id) in runs) { w.U32(start); w.U32(end); w.U32(id); }
        });
        // Format 4 has a 16-bit length, so a font with very many runs (a sparse CJK set) keeps only the full map.
        var both = format4.Length <= ushort.MaxValue;
        return Bytes(w =>
        {
            w.U16(0); w.U16(both ? 2 : 1);
            if (both) { w.U16(3); w.U16(1); w.U32(20); }
            w.U16(3); w.U16(10); w.U32(both ? 20 + format4.Length : 12);
            if (both) w.Raw(format4);
            w.Raw(format12);
        });
    }

    private static byte[] Name(GameMakerFont font)
    {
        var family = font.DisplayName?.Content is { Length: > 0 } shown ? shown : font.Name?.Content ?? "Font";
        var style = (font.Bold, font.Italic) switch { (true, true) => "Bold Italic", (true, _) => "Bold", (_, true) => "Italic", _ => "Regular" };
        static string Ascii(string text) => new([.. text.Where(ch => ch is > ' ' and < (char)127 and not ('[' or ']' or '(' or ')' or '{' or '}' or '<' or '>' or '/' or '%'))]);
        var ascii = Ascii(family) is { Length: > 0 } latin ? latin : Ascii(font.Name?.Content ?? "") is { Length: > 0 } inner ? inner : "Font";
        var postScript = (ascii + "-" + Ascii(style))[..Math.Min(63, ascii.Length + 1 + Ascii(style).Length)]; // at most 63 characters
        string[] names = ["", family, style, family + " " + style, family + " " + style, "Version 1.0", postScript];
        var records = Enumerable.Range(1, 6).Select(id => (Id: id, Text: Encoding.BigEndianUnicode.GetBytes(names[id]))).ToList();
        return Bytes(w =>
        {
            w.U16(0); w.U16(records.Count); w.U16(6 + 12 * records.Count);
            var offset = 0;
            foreach (var (id, text) in records) { w.U16(3); w.U16(1); w.U16(0x409); w.U16(id); w.U16(text.Length); w.U16(offset); offset += text.Length; }
            foreach (var (_, text) in records) w.Raw(text);
        });
    }

    private static byte[]? Kern(GameMakerFont font, Dictionary<ushort, int> gid, int unit)
    {
        var pairs = font.Glyphs.SelectMany(g => g.Kerning.Select(k => (Left: (ushort)k.Character, Right: g.Character, Amount: k.ShiftModifier * unit)))
            .Where(p => p.Amount != 0 && gid.ContainsKey(p.Left) && gid.ContainsKey(p.Right))
            .Select(p => (Left: gid[p.Left], Right: gid[p.Right], p.Amount)).DistinctBy(p => (p.Left, p.Right)).OrderBy(p => p.Left).ThenBy(p => p.Right).ToList();
        if (pairs.Count == 0) return null;

        // A subtable's length is 16-bit, so many pairs go into several; their adjustments add up.
        // shortcut: Windows reads only the first subtable, so it misses pairs past 10000; write them to GPOS if a font ever needs more.
        var parts = pairs.Chunk(10000).ToList();
        return Bytes(w =>
        {
            w.U16(0); w.U16(parts.Count);
            foreach (var part in parts)
            {
                var range = 6 * (1 << (int)Math.Log2(part.Length));
                w.U16(0); w.U16(14 + 6 * part.Length); w.U16(1); // horizontal kerning subtable
                w.U16(part.Length); w.U16(range); w.U16((int)Math.Log2(range / 6)); w.U16(6 * part.Length - range);
                foreach (var (left, right, amount) in part) { w.U16(left); w.U16(right); w.I16(amount); }
            }
        });
    }

    // The table directory, each table padded to four bytes, and the whole-file checksum in head.
    private static byte[] Assemble(SortedDictionary<string, byte[]> tables)
    {
        var n = tables.Count;
        var range = 16 * (1 << (int)Math.Log2(n));
        var output = new MemoryStream();
        output.Write(Bytes(w => { w.U32(0x00010000); w.U16(n); w.U16(range); w.U16((int)Math.Log2(range / 16)); w.U16(16 * n - range); }));
        var offset = 12 + 16 * n;
        var headAt = 0;
        foreach (var (tag, data) in tables)
        {
            if (tag == "head") headAt = offset;
            output.Write(Bytes(w => { w.Raw(Encoding.ASCII.GetBytes(tag)); w.U32((int)Checksum(data)); w.U32(offset); w.U32(data.Length); }));
            offset += (data.Length + 3) & ~3;
        }

        foreach (var data in tables.Values)
        {
            output.Write(data);
            while (output.Length % 4 != 0) output.WriteByte(0);
        }

        var file = output.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(headAt + 8), 0xB1B0AFBA - Checksum(file));
        return file;
    }

    private static uint Checksum(byte[] data)
    {
        uint sum = 0;
        Span<byte> word = stackalloc byte[4];
        for (var i = 0; i < data.Length; i += 4)
        {
            word.Clear();
            data.AsSpan(i, Math.Min(4, data.Length - i)).CopyTo(word);
            sum += BinaryPrimitives.ReadUInt32BigEndian(word);
        }

        return sum;
    }

    private static byte[] Bytes(Action<BigEndian> write)
    {
        var writer = new BigEndian();
        write(writer);
        return writer.Stream.ToArray();
    }

    private sealed class BigEndian
    {
        public MemoryStream Stream { get; } = new();

        public void U8(int value) => Stream.WriteByte((byte)value);

        public void U16(int value) => Raw([(byte)(value >> 8), (byte)value]);

        public void I16(int value) => U16((ushort)Math.Clamp(value, short.MinValue, short.MaxValue));

        public void U32(int value) => Raw([(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);

        public void I64(long value)
        {
            U32((int)(value >> 32));
            U32((int)value);
        }

        public void Raw(ReadOnlySpan<byte> bytes) => Stream.Write(bytes);
    }
}
