using System.Buffers.Binary;

namespace G3MStudio.Core.Workspace;

/// <summary>
/// Reads which characters a TrueType or OpenType file has a glyph for, from its character map (the cmap table). Only characters a GameMaker font can hold count:
/// the basic multilingual plane (a glyph keeps its character in 16 bits) without control characters, surrogates and the two noncharacters at its end.
/// A collection (.ttc, .otc) is read from its first font, the one a font renderer opens by default.
/// </summary>
public static class FontCoverage
{
    public static IReadOnlyList<ushort> Characters(ReadOnlySpan<byte> file)
    {
        var found = new SortedSet<ushort>();
        try
        {
            var font = file is [(byte)'t', (byte)'t', (byte)'c', (byte)'f', ..] ? (int)U32(file, 12) : 0;
            var cmap = Table(file, font, "cmap");
            if (cmap < 0) return [];
            // Format 12 maps every plane and is the full table when a font has it; format 4 is the BMP table most fonts keep; format 6 is one run of characters.
            int best = -1, bestFormat = 0;
            for (int i = 0, count = U16(file, cmap + 2); i < count; i++)
            {
                var record = cmap + 4 + i * 8;
                var (platform, encoding) = (U16(file, record), U16(file, record + 2));
                var at = cmap + (int)U32(file, record + 4);
                var format = U16(file, at);
                var unicode = platform == 0 || (platform == 3 && encoding is 1 or 10);
                if (!unicode || Rank(format) <= Rank(bestFormat)) continue;
                (best, bestFormat) = (at, format);
            }

            if (best < 0) return [];
            if (bestFormat == 12) ReadFormat12(file, best, found);
            else if (bestFormat == 6) ReadFormat6(file, best, found);
            else ReadFormat4(file, best, found);
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            // A cut or broken table: what was read before the break is kept.
        }

        return [.. found];
    }

    // Which table wins when a font has several: the full one, then the BMP one, then a single run; 0 for a format this reader skips.
    private static int Rank(int format) => format switch { 12 => 3, 4 => 2, 6 => 1, _ => 0 };

    /// <summary>True for a character a glyph of a GameMaker font can be made for (see the class remarks).</summary>
    public static bool Usable(int c) => c is >= 0x20 and <= 0xFFFD and not (>= 0x7F and <= 0x9F) and not (>= 0xD800 and <= 0xDFFF);

    private static void ReadFormat4(ReadOnlySpan<byte> f, int at, SortedSet<ushort> found)
    {
        var segments = U16(f, at + 6) / 2;
        var budget = 1 << 20; // segments of a broken table can overlap; a real one covers each character once
        var ends = at + 14;
        var starts = ends + segments * 2 + 2;
        var deltas = starts + segments * 2;
        var offsets = deltas + segments * 2;
        for (var s = 0; s < segments; s++)
        {
            int end = U16(f, ends + s * 2), start = U16(f, starts + s * 2), delta = U16(f, deltas + s * 2), offset = U16(f, offsets + s * 2);
            for (var c = start; c <= end && budget-- > 0; c++)
            {
                if (!Usable(c)) continue;
                var glyph = offset == 0 ? (c + delta) & 0xFFFF : Indexed(f, offsets + s * 2 + offset + (c - start) * 2, delta);
                if (glyph != 0) found.Add((ushort)c);
            }
        }
    }

    private static void ReadFormat6(ReadOnlySpan<byte> f, int at, SortedSet<ushort> found)
    {
        int first = U16(f, at + 6), count = U16(f, at + 8);
        for (var i = 0; i < count && first + i <= 0xFFFF; i++)
            if (Usable(first + i) && U16(f, at + 10 + i * 2) != 0) found.Add((ushort)(first + i));
    }

    private static int Indexed(ReadOnlySpan<byte> f, int at, int delta)
    {
        var glyph = U16(f, at);
        return glyph == 0 ? 0 : (glyph + delta) & 0xFFFF;
    }

    private static void ReadFormat12(ReadOnlySpan<byte> f, int at, SortedSet<ushort> found)
    {
        var groups = U32(f, at + 12);
        var budget = 1 << 20; // as in format 4: overlapping groups of a broken table must not loop for minutes
        for (var g = 0u; g < groups && budget > 0; g++)
        {
            var group = at + 16 + (int)g * 12;
            uint start = U32(f, group), end = Math.Min(U32(f, group + 4), 0xFFFF), glyph = U32(f, group + 8);
            for (var c = start; c <= end && budget-- > 0; c++)
                if (Usable((int)c) && glyph + (c - start) != 0) found.Add((ushort)c);
        }
    }

    // The offset of a table of the font whose table directory starts at the given offset, or -1.
    private static int Table(ReadOnlySpan<byte> f, int font, string tag)
    {
        for (int i = 0, count = U16(f, font + 4); i < count; i++)
        {
            var record = font + 12 + i * 16;
            if (f[record] == tag[0] && f[record + 1] == tag[1] && f[record + 2] == tag[2] && f[record + 3] == tag[3]) return (int)U32(f, record + 8);
        }

        return -1;
    }

    private static int U16(ReadOnlySpan<byte> f, int at) => BinaryPrimitives.ReadUInt16BigEndian(f.Slice(at, 2));

    private static uint U32(ReadOnlySpan<byte> f, int at) => BinaryPrimitives.ReadUInt32BigEndian(f.Slice(at, 4));
}
