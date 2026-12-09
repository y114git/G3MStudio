using System.Globalization;
using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.References;

namespace G3MStudio.Core.Workspace;

#pragma warning disable CA1001 // the entry belongs to the sprite or is taken out of it again; the model disposes it
/// <summary>
/// Uses a rectangle of an existing texture page as a sprite frame with no new page: an item already covering it is reused, else a new page item points at it.
/// Modes: a new sprite, a new frame of a sprite of the same size, or the page item alone. Undo takes out what this edit added.
/// </summary>
public sealed partial class SpriteFromAreaCommand(string page, (int X, int Y, int W, int H) area, string mode, string sprite = "") : EditCommand
{
    public const string Name = "spriteFromArea";
    public const string NewSprite = "newSprite";
    public const string AddFrame = "addFrame";
    public const string ItemOnly = "itemOnly";

    private readonly int x = area.X, y = area.Y, width = area.W, height = area.H;
    private GameMakerTexturePageItem? _added;
    private GameMakerSprite? _created;
    private GameMakerSprite.TextureEntry? _entry;
    private GameMakerTexturePageItem? _item; // set once applied: a redo brings back the same item, sprite and frame, which later edits point at

    public override string Kind => Name;

    public override string Editor => "sprites";

    public override IReadOnlyDictionary<string, string> Args => new Dictionary<string, string>
    {
        ["page"] = page,
        ["x"] = x.ToString(CultureInfo.InvariantCulture),
        ["y"] = y.ToString(CultureInfo.InvariantCulture),
        ["width"] = width.ToString(CultureInfo.InvariantCulture),
        ["height"] = height.ToString(CultureInfo.InvariantCulture),
        ["mode"] = mode,
        ["sprite"] = sprite,
    };

    public static SpriteFromAreaCommand FromArgs(IReadOnlyDictionary<string, string> a) => new(a["page"], (Int(a["x"]), Int(a["y"]), Int(a["width"]), Int(a["height"])), a["mode"], a.GetValueOrDefault("sprite") ?? "");

    public override void Apply(GameMakerData data)
    {
        var texture = data.EmbeddedTextures.FirstOrDefault(t => t?.Name?.Content == page) ?? throw new InvalidOperationException($"Texture page '{page}' does not exist.");
        if (Problem(texture, x, y, width, height) is { } problem) throw new InvalidOperationException(problem);
        var item = _item ?? Existing(data, texture, x, y, width, height);
        if (_item is null)
        {
            _added = null;
            item ??= _added = NewItem(texture, x, y, width, height);
        }

        if (_added is not null) data.TexturePageItems.Add(_added);

        try
        {
            switch (mode)
            {
                case ItemOnly:
                    break;
                case NewSprite:
                    if (!RenameService.IsValidName(sprite) || RenameService.IsNameInUse(data, sprite)) throw new InvalidOperationException($"'{sprite}' is not a free plain name.");
                    if (_created is not null) data.Sprites.Add(_created);
                    else _created = SpriteTemplate.Create(data, sprite, item);
                    break;
                case AddFrame:
                    var target = data.Sprites.FirstOrDefault(s => s?.Name?.Content == sprite) ?? throw new InvalidOperationException($"Sprite '{sprite}' does not exist.");
                    if (target.Width != width || target.Height != height) throw new InvalidOperationException($"The sprite is {target.Width} by {target.Height}, the area is {width} by {height}.");
                    _entry ??= new GameMakerSprite.TextureEntry { Texture = item };
                    target.Textures.Add(_entry);
                    break;
                default:
                    throw new InvalidDataException($"Unknown mode '{mode}'.");
            }
        }
        catch
        {
            if (_added is not null) data.TexturePageItems.Remove(_added);
            throw;
        }

        _item = item;
    }

    public override void Revert(GameMakerData data)
    {
        // what this edit added is kept for a redo
        if (_created is not null) data.Sprites.Remove(_created);
        if (_entry is not null) data.Sprites.FirstOrDefault(s => s?.Name?.Content == sprite)?.Textures.Remove(_entry);
        if (_added is not null) data.TexturePageItems.Remove(_added);
    }
}
#pragma warning restore CA1001
