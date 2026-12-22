using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using G3MStudio.Core.Localization;
using QuestPatcher.Zip;

namespace G3MStudio.Core.Packages;

/// <summary>
/// Writes a package entry by entry: files that did not change are copied byte for byte from the original, changed and new ones are written
/// from disk, and every uncompressed file starts aligned (4 bytes, 16 KB pages for native libraries) the way Android maps them.
/// </summary>
internal sealed class ZipRewrite
{
    private readonly Stream _output;

    public ZipRewrite(Stream output) => _output = output;

    public sealed record Entry(string Name, ushort Method, ushort Time, ushort Date, uint Crc, long CompressedSize, long Size, long HeaderOffset);

    private readonly List<(Entry Entry, long Offset)> _written = [];

    public static List<Entry> Read(Stream zip)
    {
        var tail = new byte[(int)Math.Min(zip.Length, 22 + ushort.MaxValue)];
        zip.Seek(-tail.Length, SeekOrigin.End);
        zip.ReadExactly(tail);
        var end = tail.Length - 22;
        while (end >= 0 && BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end)) != 0x06054b50) end--;
        if (end < 0) throw new InvalidDataException(Localizer.Current["apkText.notZip"]);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(end + 10));
        var size = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end + 12));
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end + 16));
        if (count == ushort.MaxValue || offset == uint.MaxValue) throw new InvalidDataException(Localizer.Current["apkText.largeZipUnsupported"]);
        if ((long)offset + size > zip.Length) throw new InvalidDataException(Localizer.Current["apkText.directoryDamaged"]);
        var directory = new byte[size];
        zip.Seek(offset, SeekOrigin.Begin);
        zip.ReadExactly(directory);
        var entries = new List<Entry>(count);
        for (var at = 0; entries.Count < count;)
        {
            var d = directory.AsSpan(Math.Min(at, directory.Length));
            if (d.Length < 46 || d.Length < 46 + BinaryPrimitives.ReadUInt16LittleEndian(d[28..]) || BinaryPrimitives.ReadUInt32LittleEndian(d) != 0x02014b50) throw new InvalidDataException(Localizer.Current["apkText.directoryDamaged"]);
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(d[28..]);
            entries.Add(new Entry(Encoding.UTF8.GetString(d.Slice(46, nameLength)), BinaryPrimitives.ReadUInt16LittleEndian(d[10..]), BinaryPrimitives.ReadUInt16LittleEndian(d[12..]),
                BinaryPrimitives.ReadUInt16LittleEndian(d[14..]), BinaryPrimitives.ReadUInt32LittleEndian(d[16..]), BinaryPrimitives.ReadUInt32LittleEndian(d[20..]),
                BinaryPrimitives.ReadUInt32LittleEndian(d[24..]), BinaryPrimitives.ReadUInt32LittleEndian(d[42..])));
            at += 46 + nameLength + BinaryPrimitives.ReadUInt16LittleEndian(d[30..]) + BinaryPrimitives.ReadUInt16LittleEndian(d[32..]);
        }

        return entries;
    }

    /// <summary>Copies an entry of <paramref name="source"/> as it is stored there, without unpacking it.</summary>
    public void Copy(Stream source, Entry entry)
    {
        var header = new byte[30];
        source.Seek(entry.HeaderOffset, SeekOrigin.Begin);
        source.ReadExactly(header);
        source.Seek(BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(26)) + BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(28)), SeekOrigin.Current);
        var offset = WriteHeader(entry);
        CopyBytes(source, _output, entry.CompressedSize);
        _written.Add((entry, offset));
    }

    /// <summary>Writes a file from disk, uncompressed when <paramref name="stored"/>.</summary>
    public void Add(string name, string path, bool stored)
    {
        using var file = File.OpenRead(path);
        var entry = new Entry(name, stored ? (ushort)0 : (ushort)8, 0, 33, 0, 0, file.Length, 0); // 1980-01-01, as the Android build tools write it
        var offset = WriteHeader(entry);
        var start = _output.Position;
        uint crc;
        if (stored) crc = file.CopyToCrc32(_output);
        else
        {
            using var deflate = new DeflateStream(_output, CompressionLevel.Optimal, leaveOpen: true);
            crc = file.CopyToCrc32(deflate);
        }

        var end = _output.Position;
        entry = entry with { Crc = crc, CompressedSize = end - start };
        _output.Seek(offset + 14, SeekOrigin.Begin); // the sizes are known only now
        Span<byte> sizes = stackalloc byte[12];
        WriteSizes(sizes, entry);
        _output.Write(sizes);
        _output.Seek(end, SeekOrigin.Begin);
        _written.Add((entry, offset));
    }

    /// <summary>Writes the central directory that ends the file.</summary>
    public void Finish()
    {
        var start = _output.Position;
        foreach (var (entry, offset) in _written)
        {
            var name = Encoding.UTF8.GetBytes(entry.Name);
            var d = new byte[46];
            BinaryPrimitives.WriteUInt32LittleEndian(d, 0x02014b50);
            BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(4), 20);
            BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(6), 20);
            BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(8), 0x800); // UTF-8 names
            BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(10), entry.Method);
            BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(12), entry.Time);
            BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(14), entry.Date);
            WriteSizes(d.AsSpan(16), entry);
            BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(28), (ushort)name.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(42), Checked(offset));
            _output.Write(d);
            _output.Write(name);
        }

        if (_written.Count >= ushort.MaxValue) throw new IOException(Localizer.Current["apkText.tooManyFiles"]);
        var e = new byte[22];
        BinaryPrimitives.WriteUInt32LittleEndian(e, 0x06054b50);
        BinaryPrimitives.WriteUInt16LittleEndian(e.AsSpan(8), (ushort)_written.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(e.AsSpan(10), (ushort)_written.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(e.AsSpan(12), Checked(_output.Position - start));
        BinaryPrimitives.WriteUInt32LittleEndian(e.AsSpan(16), Checked(start));
        _output.Write(e);
    }

    private long WriteHeader(Entry entry)
    {
        var offset = _output.Position;
        var name = Encoding.UTF8.GetBytes(entry.Name);
        // Uncompressed data is padded to its alignment with an Android alignment field (0xD935: id, size, the alignment, zeros).
        var align = entry.Method != 0 ? 0 : entry.Name.EndsWith(".so", StringComparison.Ordinal) ? 16384 : 4;
        var padding = align == 0 ? 0 : 6 + (int)((align - (offset + 30 + name.Length + 6) % align) % align);
        var h = new byte[30 + padding];
        BinaryPrimitives.WriteUInt32LittleEndian(h, 0x04034b50);
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(4), 20);
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(6), 0x800);
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(8), entry.Method);
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(10), entry.Time);
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(12), entry.Date);
        WriteSizes(h.AsSpan(14), entry);
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(26), (ushort)name.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(28), (ushort)padding);
        _output.Write(h.AsSpan(0, 30));
        _output.Write(name);
        if (padding > 0)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(30), 0xD935);
            BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(32), (ushort)(padding - 4));
            BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(34), (ushort)align);
            _output.Write(h.AsSpan(30));
        }

        return offset;
    }

    private static void WriteSizes(Span<byte> span, Entry entry)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(span, entry.Crc);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], Checked(entry.CompressedSize));
        BinaryPrimitives.WriteUInt32LittleEndian(span[8..], Checked(entry.Size));
    }

    private static uint Checked(long value) => value <= uint.MaxValue ? (uint)value : throw new IOException(Localizer.Current["apkText.tooLarge"]);

    private static void CopyBytes(Stream from, Stream to, long count)
    {
        var buffer = new byte[81920];
        while (count > 0)
        {
            var read = from.Read(buffer, 0, (int)Math.Min(buffer.Length, count));
            if (read == 0) throw new EndOfStreamException(Localizer.Current["apkText.truncated"]);
            to.Write(buffer, 0, read);
            count -= read;
        }
    }
}
