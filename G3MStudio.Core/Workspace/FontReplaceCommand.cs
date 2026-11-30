using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.Util;
using ImageMagick;

namespace G3MStudio.Core.Workspace;

/// <summary>Where a glyph sits on the font's sheet and how far it moves the pen.</summary>
public readonly record struct GlyphRect(ushort X, ushort Y, ushort Width, ushort Height, short Shift, short Offset);

/// <summary>
/// Draws the glyphs of a font again from a TrueType or OpenType file at the font's size: every glyph the font already has is rendered (white on transparent),
/// packed into the font's own texture region and given its new rectangle and advance. With <c>allCharacters</c> the font first gets one glyph for every character
/// the file has (see <see cref="FontCoverage"/>). Glyphs that do not fit the region get a bigger sheet: the font's page grows when the sheet is all it holds,
/// otherwise the sheet goes onto a texture page of its own and the old region stays where it was, unused. The old sheet and glyphs are kept, so Undo puts them back.
/// shortcut: one sharp bitmap per glyph with no kerning; upgrade when a mod needs kerning pairs.
/// </summary>
#pragma warning disable CA1001, CA2000 // the images belong to the page, which the model disposes; a prepared drawing is disposed when it is applied or replaced
public sealed partial class FontReplaceCommand(string font, byte[] fontFile, bool allCharacters = false) : EditCommand
{
    public const string Name = "fontReplace";
    public const int MaxFontBytes = 32 * 1024 * 1024; // the large CJK fonts are about 20 MiB

    // Item is the sheet's source, target and bounding size; Page is the size of its page.
    private sealed record State(GMImage Image, (ushort, ushort, ushort, ushort, ushort, ushort) Item, (int Width, int Height) Page, float EmSize, uint Ascender, uint LineHeight, List<GlyphRect> Glyphs);

    private State? _before;
    private State? _after;

    private byte[] FontFile => fontFile;

    public override string Kind => Name;

    public override string Editor => "fonts";

    public override IReadOnlyDictionary<string, string> Args { get; } = allCharacters
        ? new Dictionary<string, string> { ["font"] = font, ["file"] = Convert.ToBase64String(fontFile), ["chars"] = "file" }
        : new Dictionary<string, string> { ["font"] = font, ["file"] = Convert.ToBase64String(fontFile) };

    public override IReadOnlyList<ProjectTouch>? Touches => [new("Fonts", font)];

    public static FontReplaceCommand FromArgs(IReadOnlyDictionary<string, string> a) => new(a["font"], Convert.FromBase64String(a["file"]), a.GetValueOrDefault("chars") == "file");

    /// <summary>True for the first bytes of a TrueType, OpenType or font collection file.</summary>
    public static bool LooksLikeFont(byte[] b) => b.Length > 12 && (b is [0x00, 0x01, 0x00, 0x00, ..] or [(byte)'O', (byte)'T', (byte)'T', (byte)'O', ..] or [(byte)'t', (byte)'r', (byte)'u', (byte)'e', ..] or [(byte)'t', (byte)'t', (byte)'c', (byte)'f', ..]);

    private GameMakerFont Find(GameMakerData data) => data.Fonts.FirstOrDefault(f => f?.Name?.Content == font) ?? throw new InvalidOperationException($"Font '{font}' does not exist.");

    // Grown: the atlas is bigger than the font's region. OwnPage is then the font's page made again at the new size, or null when the page holds more than
    // the font's sheet and the atlas goes onto a new page.
    private readonly record struct Drawing(MagickImage Atlas, List<GlyphRect> Rects, uint Ascender, uint LineHeight, PreparedTextureReplace? Replace, bool Grown, GMImage? OwnPage);

    // The sheet a grown replace made, and the region the font had before it.
    private GameMakerTexturePageItem? _grown;
    private GameMakerTexturePageItem? _old;

    private Drawing? _prepared;

    /// <summary>
    /// Draws the glyphs and builds the new texture page ahead of <see cref="Apply"/>, which takes up to a second for a large font. Call with the model locked
    /// for reading, from any thread; the edit under the write lock then only swaps the page in. Without it, Apply does the work itself (the journal replay).
    /// </summary>
    public void Prepare(GameMakerData data)
    {
        _prepared?.Atlas.Dispose();
        _prepared = Draw(data, Find(data), true);
    }

    private Drawing Draw(GameMakerData data, GameMakerFont target, bool composePage)
    {
        if (!LooksLikeFont(fontFile) || fontFile.Length > MaxFontBytes) throw new InvalidDataException("The file is not a TrueType or OpenType font, or it is larger than 32 MiB.");
        var item = target.Texture ?? throw new InvalidOperationException("The font has no texture.");
        var (atlas, rects, ascender, lineHeight) = Render(target, Characters(target), item.SourceWidth, item.SourceHeight);
        try
        {
            var grown = (atlas.Width, atlas.Height) != (item.SourceWidth, item.SourceHeight);
            var own = grown && OwnsPage(data, item) ? PageFor(atlas, item.TexturePage) : null;
            // The image work of the library's ReplaceTexture, so it can run without the write lock; Commit only swaps the page picture.
            return new Drawing(atlas, rects, ascender, lineHeight, composePage && !grown ? item.PrepareReplace(atlas) : null, grown, own);
        }
        catch
        {
            atlas.Dispose();
            throw;
        }
    }

    public override void Revert(GameMakerData data)
    {
        var target = Find(data);
        var before = _before ?? throw new InvalidOperationException("The font was never replaced.");
        if (_grown is not null)
        {
            target.Texture = _old ?? throw new InvalidOperationException("The font lost its old sheet.");
            SpriteTemplate.RemoveItem(data, _grown);
            _grown = null;
        }

        if (_oldGlyphs is not null) (target.Glyphs, target.RangeStart, target.RangeEnd) = (_oldGlyphs, _oldRange.Start, _oldRange.End);
        Put(target, before);
    }
}
