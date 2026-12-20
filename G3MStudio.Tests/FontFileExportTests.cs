using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MStudio.Core.Workspace;
using SkiaSharp;

namespace G3MStudio.Tests;

public sealed class FontFileExportTests
{
    // Two glyphs on a 10 x 8 sheet: "I" is a 2 x 6 bar at (1, 1), "L" is a bar with a foot at (5, 1); the line is 8 pixels with the baseline 6 down.
    private static (GameMakerFont Font, PixelBuffer Sheet) Sample()
    {
        var sheet = new PixelBuffer(10, 8);
        var ink = new Rgba(255, 255, 255, 255);
        for (var y = 1; y < 7; y++) { sheet.Set(1, y, ink); sheet.Set(2, y, ink); sheet.Set(5, y, ink); }
        for (var x = 5; x < 9; x++) sheet.Set(x, 6, ink);
        var font = new GameMakerFont { EmSize = 8, Ascender = 7 };
        font.Glyphs.Add(new GameMakerFont.Glyph { Character = 'I', SourceX = 0, SourceY = 0, SourceWidth = 4, SourceHeight = 8, Shift = 4, Offset = 0 });
        var l = new GameMakerFont.Glyph { Character = 'L', SourceX = 4, SourceY = 0, SourceWidth = 6, SourceHeight = 8, Shift = 6, Offset = 1 };
        l.Kerning.Add(new GameMakerFont.Glyph.GlyphKerning { Character = (short)'I', ShiftModifier = -1 });
        font.Glyphs.Add(l);
        return (font, sheet);
    }

    [Fact]
    public void ATrueTypeFontTracesTheGlyphPixelsAndKeepsAdvancesAndKerning()
    {
        var (font, sheet) = Sample();
        var file = FontFileExport.TrueType(font, sheet);

        using var data = SKData.CreateCopy(file);
        using var typeface = SKTypeface.FromData(data);
        Assert.NotNull(typeface);
        Assert.Equal(3, typeface.GlyphCount); // .notdef, I, L
        const int unit = 1024 / 8; // font units per pixel
        Assert.Equal(8 * unit, typeface.UnitsPerEm);
        using var skFont = new SKFont(typeface, 8); // one pixel per font pixel
        var ids = skFont.GetGlyphs("IL");
        Assert.All(ids, id => Assert.NotEqual((ushort)0, id));

        // Pixel rows 1 to 6 sit from 6 above the baseline (ascender 7) down to the baseline itself.
        using (var bar = skFont.GetGlyphPath(ids[0])) Assert.Equal(new SKRect(1, -6, 3, 0), bar.Bounds);
        using (var foot = skFont.GetGlyphPath(ids[1])) Assert.Equal(new SKRect(2, -6, 6, 0), foot.Bounds); // offset 1 moves it right
        Assert.Equal([4f, 6f], skFont.GetGlyphWidths(ids));
        // The pair "I" then "L" closes up by one pixel: one pair in the kern table, glyph 1 then glyph 2.
        var kern = typeface.GetTableData(0x6B65726E); // the tag "kern"
        Assert.Equal((1, 1, 2, -unit), (System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(kern.AsSpan(10)), System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(kern.AsSpan(18)),
            System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(kern.AsSpan(20)), System.Buffers.Binary.BinaryPrimitives.ReadInt16BigEndian(kern.AsSpan(22))));
    }

    [Fact]
    public void AGlyphManyTimesWiderThanTheLineStillKeepsItsShape()
    {
        var sheet = new PixelBuffer(300, 8);
        for (var x = 0; x < 300; x++) sheet.Set(x, 3, new Rgba(255, 255, 255, 255));
        using var font = new GameMakerFont();
        font.Glyphs.Add(new GameMakerFont.Glyph { Character = '-', SourceWidth = 300, SourceHeight = 8, Shift = 300 });

        using var data = SKData.CreateCopy(FontFileExport.TrueType(font, sheet));
        using var typeface = SKTypeface.FromData(data);
        using var skFont = new SKFont(typeface, 8);
        var id = skFont.GetGlyphs("-")[0];
        using var path = skFont.GetGlyphPath(id);
        Assert.Equal(new SKRect(0, -3, 300, -2), path.Bounds); // ascent is 6 of the 8 pixels (0.8 rounded)
        Assert.Equal(300f, skFont.GetGlyphWidths([id])[0]);
    }

    [Fact]
    public void ABmFontDescribesEveryGlyphOnTheSheetWithItsKerning()
    {
        var (font, _) = Sample();
        var text = FontFileExport.BmFont(font, 10, 8, "sample.png");
        Assert.Contains("common lineHeight=8 base=7 scaleW=10 scaleH=8 pages=1", text, StringComparison.Ordinal);
        Assert.Contains("page id=0 file=\"sample.png\"", text, StringComparison.Ordinal);
        Assert.Contains("char id=76 x=4 y=0 width=6 height=8 xoffset=1 yoffset=0 xadvance=6", text, StringComparison.Ordinal);
        Assert.Contains("kerning first=73 second=76 amount=-1", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheFontEditorExportsAGameFontAsTrueTypeAndAsBmFont()
    {
        string? file = null;
        string? name = null;
        var characters = 0;
        foreach (var candidate in Corpus.Files(Corpus.Folder))
        {
            using var probe = await GameMakerIO.ReadAsync(candidate, cancellationToken: TestContext.Current.CancellationToken);
            if (probe.Fonts.Where(f => f.Texture is not null && f.Glyphs.Count is > 20 and < 200).OrderBy(f => f.Glyphs.Count).FirstOrDefault() is { } found)
            {
                (file, name, characters) = (candidate, found.Name.Content, found.Glyphs.Select(g => g.Character).Distinct().Count());
                break;
            }
        }

        Assert.False(file is null || name is null, "no corpus file has a small font");
        using var dir = new TempDir();
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                await window.OpenAsync(file!);
                await window.ExportFontAsync(name!, false, dir.File("out.ttf"));
                // A sheet already beside the description is replaced only when the user says so.
                await File.WriteAllTextAsync(dir.File("out_0.png"), "mine", TestContext.Current.CancellationToken);
                window.Confirmer = (_, _) => Task.FromResult(false);
                await window.ExportFontAsync(name!, true, dir.File("out.fnt"));
                Assert.False(File.Exists(dir.File("out.fnt")));
                window.Confirmer = (_, _) => Task.FromResult(true);
                await window.ExportFontAsync(name!, true, dir.File("out.fnt"));
                Assert.DoesNotContain(window.Notifications.Active, n => n.Level == Core.Notifications.NotificationLevel.Error);
            }
            finally { window.Close(); }
        });

        using var data = SKData.Create(dir.File("out.ttf"));
        using var typeface = SKTypeface.FromData(data);
        Assert.Equal(characters + 1, typeface.GlyphCount);
        Assert.Contains($"chars count={characters}", await File.ReadAllTextAsync(dir.File("out.fnt"), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal(0x89, (await File.ReadAllBytesAsync(dir.File("out_0.png"), TestContext.Current.CancellationToken))[0]); // a PNG now, not the file it replaced
    }
}
