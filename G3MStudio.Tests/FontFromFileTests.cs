using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

public sealed class FontFromFileTests
{
    [Fact]
    public void ANewFontFromAFileGetsEveryCharacterOfTheFileOnItsOwnPageAndUndoTakesItAllOut()
    {
        using var data = TestData.Create();
        TestData.AddPage(data);
        var (pages, items) = (data.EmbeddedTextures.Count, data.TexturePageItems.Count);
        var bytes = File.ReadAllBytes(Corpus.Font);
        var characters = FontCoverage.Characters(bytes);
        Assert.True(characters.Count > 95 && characters.Contains('A') && !characters.Contains('\n'));
        var history = new EditHistory(data);
        history.Execute(ResourceTemplates.NewFont(data, "fnt_vt", bytes));
        Assert.Equal(pages + 1, data.EmbeddedTextures.Count); // the sheet of the new font grew in place: no page is left blank
        var font = data.Fonts.Single(f => f.Name.Content == "fnt_vt");
        Assert.Equal(characters, [.. font.Glyphs.Select(g => g.Character)]);
        Assert.True(font.RangeStart == characters[0] && font.RangeEnd == characters[^1]);
        Assert.All(font.Glyphs.Where(g => g.Character == 'A'), g => Assert.True(g.SourceWidth > 0 && g.SourceHeight > 0));
        Assert.All(font.Glyphs, g => Assert.True(g.SourceX + g.SourceWidth <= font.Texture.SourceWidth && g.SourceY + g.SourceHeight <= font.Texture.SourceHeight));
        Assert.True(font.Texture.SourceWidth <= font.Texture.TexturePage.TextureWidth && font.Texture.SourceHeight <= font.Texture.TexturePage.TextureHeight);

        history.Undo();
        Assert.DoesNotContain(data.Fonts, f => f.Name.Content == "fnt_vt");
        Assert.Equal((pages, items), (data.EmbeddedTextures.Count, data.TexturePageItems.Count));
        history.Redo();
        Assert.Equal(characters.Count, data.Fonts.Single(f => f.Name.Content == "fnt_vt").Glyphs.Count);
    }

    [Fact]
    public void ASheetAloneOnItsPageGrowsThePageAndUndoShrinksItBack()
    {
        using var data = TestData.Create();
        TestData.AddPage(data);
        var history = new EditHistory(data);
        history.Execute(ResourceTemplates.New(data, "fonts", "fnt_big"));
        var font = data.Fonts.Single(f => f.Name.Content == "fnt_big");
        font.EmSize = 60; // 95 glyphs at 60 do not fit the 256 by 128 sheet of a new font
        var (item, page, pages) = (font.Texture, font.Texture.TexturePage, data.EmbeddedTextures.Count);
        var (pageSize, itemSize) = ((page.TextureWidth, page.TextureHeight), (item.SourceWidth, item.SourceHeight));
        var replace = new FontReplaceCommand("fnt_big", File.ReadAllBytes(Corpus.Font));
        replace.Prepare(data);
        history.Execute(replace);
        Assert.Same(item, font.Texture);
        Assert.Equal(pages, data.EmbeddedTextures.Count);
        Assert.True(item.SourceHeight > 128 && page.TextureHeight >= item.SourceHeight && page.TextureWidth >= item.SourceWidth);
        Assert.All(font.Glyphs, g => Assert.True(g.SourceX + g.SourceWidth <= item.SourceWidth && g.SourceY + g.SourceHeight <= item.SourceHeight));
        var grown = font.Glyphs.Select(g => (g.SourceX, g.SourceY, g.SourceWidth)).ToList();

        history.Undo();
        Assert.Equal((pageSize, itemSize), ((page.TextureWidth, page.TextureHeight), (item.SourceWidth, item.SourceHeight)));
        history.Redo();
        Assert.Equal(grown, [.. font.Glyphs.Select(g => (g.SourceX, g.SourceY, g.SourceWidth))]);
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "the data owns the page item")]
    public void ASheetOnASharedPageGetsAPageOfItsOwnAndUndoPutsTheOldOneBack()
    {
        using var data = TestData.Create();
        TestData.AddPage(data);
        var history = new EditHistory(data);
        history.Execute(ResourceTemplates.New(data, "fonts", "fnt_big"));
        var font = data.Fonts.Single(f => f.Name.Content == "fnt_big");
        font.EmSize = 60;
        var old = font.Texture;
        data.TexturePageItems.Add(new G3MLib.DataFile.Models.GameMakerTexturePageItem { TexturePage = old.TexturePage, SourceX = 200, SourceWidth = 8, SourceHeight = 8 }); // another picture on the page
        var pages = data.EmbeddedTextures.Count;
        history.Execute(new FontReplaceCommand("fnt_big", File.ReadAllBytes(Corpus.Font)));
        Assert.NotSame(old, font.Texture);
        Assert.Equal(pages + 1, data.EmbeddedTextures.Count);
        var grown = font.Glyphs.Select(g => (g.SourceX, g.SourceY, g.SourceWidth)).ToList();

        history.Undo();
        Assert.Same(old, font.Texture);
        Assert.Equal(pages, data.EmbeddedTextures.Count);
        history.Redo();
        Assert.Equal(grown, [.. font.Glyphs.Select(g => (g.SourceX, g.SourceY, g.SourceWidth))]);
    }

    [Fact]
    public void AFormat12CharacterMapIsRead()
    {
        // A font with one table, cmap, holding one format 12 group: U+0410 to U+044F (Cyrillic) on glyphs 1 to 64.
        static byte[] Be(params uint[] v) => [.. v.SelectMany(x => new[] { (byte)(x >> 24), (byte)(x >> 16), (byte)(x >> 8), (byte)x })];
        static byte[] Be16(params ushort[] v) => [.. v.SelectMany(x => new[] { (byte)(x >> 8), (byte)x })];
        byte[] cmap = [.. Be16(0, 1, 3, 10), .. Be(12), .. Be16(12, 0), .. Be(28, 0, 1, 0x410, 0x44F, 1)];
        byte[] font = [.. Be(0x00010000), .. Be16(1, 16, 0, 0), .. "cmap"u8, .. Be(0, 28, (uint)cmap.Length), .. cmap];
        Assert.Equal([.. Enumerable.Range(0x410, 64).Select(c => (ushort)c)], FontCoverage.Characters(font));
    }

    [Fact]
    public void AFormat6CharacterMapIsRead()
    {
        // One cmap table in format 6: four characters from U+0410, the third on glyph 0 (no glyph).
        static byte[] Be(params uint[] v) => [.. v.SelectMany(x => new[] { (byte)(x >> 24), (byte)(x >> 16), (byte)(x >> 8), (byte)x })];
        static byte[] Be16(params ushort[] v) => [.. v.SelectMany(x => new[] { (byte)(x >> 8), (byte)x })];
        byte[] cmap = [.. Be16(0, 1, 0, 3), .. Be(12), .. Be16(6, 18, 0, 0x410, 4, 5, 6, 0, 7)];
        byte[] font = [.. Be(0x00010000), .. Be16(1, 16, 0, 0), .. "cmap"u8, .. Be(0, 28, (uint)cmap.Length), .. cmap];
        Assert.Equal([0x410, 0x411, 0x413], FontCoverage.Characters(font));
    }

    [Fact]
    public void ABrokenFontFileHasNoCharacters() => Assert.Empty(FontCoverage.Characters([.. "true"u8, 0, 9, 0, 0, 0, 0, 0, 0]));

    [Theory]
    [InlineData("a.ttf", true)]
    [InlineData("b.OTF", true)]
    [InlineData("c.ttc", true)]
    [InlineData("d.png", false)]
    public void FontFilesAreKnownByTheirExtension(string path, bool font) => Assert.Equal(font, FileImport.IsFont(path));

    [Fact]
    public async Task ADroppedFontFileMakesANewFontAndASecondDropReplacesIt()
    {
        using var dir = new TempDir();
        var file = TestData.WriteSample(dir);
        var fontFile = Path.Combine(dir.Path, "Pixel Font.ttf");
        File.Copy(Corpus.Font, fontFile);
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                await window.OpenAsync(file);
                var workspace = window.Workspaces.Current!;
                using (workspace.Lock.Write()) TestData.AddPage(workspace.Data);
                window.Confirmer = (_, _) => Task.FromResult(true);
                var before = workspace.History.Version;
                window.ImportFilePaths([fontFile]);
                // The background import adds the font before it has all its glyphs: wait until the edit is in the history.
                await CommandSweep.Until(() => workspace.History.Version != before);
                var font = workspace.Data.Fonts.Single(f => f.Name.Content == "Pixel_Font");
                Assert.Equal(FontCoverage.Characters(await File.ReadAllBytesAsync(fontFile)).Count, font.Glyphs.Count);
                var steps = workspace.History.Version;
                window.ImportFilePaths([fontFile]);
                await CommandSweep.Until(() => workspace.History.Version != steps);
                Assert.Single(workspace.Data.Fonts, f => f.Name.Content!.StartsWith("Pixel_Font", StringComparison.Ordinal));
            }
            finally
            {
                window.Close();
            }
        });
    }
}
