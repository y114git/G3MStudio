using G3MLib.DataFile;
using G3MLib.DataFile.Models;

namespace G3MStudio.Core.Workspace;

/// <summary>
/// Puts pictures into a sprite as frames, each on a texture page of its own (like <see cref="FrameOwnPictureCommand"/>): they follow the last frame, or replace every frame.
/// Undo puts the old frame list back and takes the new pages out again. <see cref="Build"/> adds the size, margin and mask changes of a replace in one undo step.
/// </summary>
#pragma warning disable CA1001 // the page items belong to the data file, which disposes them
public sealed class FramesImportCommand(string sprite, IReadOnlyList<byte[]> pictures, bool replace) : EditCommand
{
    public const string Name = "framesImport";

    private GameMakerSprite.TextureEntry[] _before = [];
    private List<GameMakerTexturePageItem> _added = [];

    public override string Kind => Name;

    public override string Editor => "sprites";

    public override IReadOnlyDictionary<string, string> Args { get; } = new Dictionary<string, string>
    {
        ["sprite"] = sprite,
        ["pictures"] = string.Join('\n', pictures.Select(Convert.ToBase64String)),
        ["replace"] = replace ? "1" : "0",
    };

    public override IReadOnlyList<ProjectTouch>? Touches => [new("Sprites", sprite), new("EmbeddedTextures", null)];

    public static FramesImportCommand FromArgs(IReadOnlyDictionary<string, string> a) =>
        new(a["sprite"], [.. a["pictures"].Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(Convert.FromBase64String)], a["replace"] == "1");

    /// <summary>
    /// The edit that imports <paramref name="frames"/>. With <paramref name="replace"/> the masks are built again from the new pictures; frames of another size than the sprite
    /// also change its size, origin and collision as <paramref name="change"/> says (<see cref="SpriteSizeChange.Default"/> when null). Without it the frames must have the size of the sprite.
    /// </summary>
    public static EditCommand Build(GameMakerData data, string sprite, IReadOnlyList<PixelBuffer> frames, bool replace, long maxPngBytes = FramePicture.MaxPngBytes, SpriteSizeChange? change = null)
    {
        if (frames.Count == 0) throw new InvalidDataException("There are no frames to import.");
        var target = data.Sprites.FirstOrDefault(s => s?.Name?.Content == sprite) ?? throw new InvalidOperationException($"Sprite '{sprite}' does not exist.");
        var (w, h) = (frames[0].Width, frames[0].Height);
        if (frames.Any(f => (f.Width, f.Height) != (w, h))) throw new InvalidDataException("The frames differ in size.");
        var same = (w, h) == ((int)target.Width, (int)target.Height);
        if (!replace && !same) throw new InvalidDataException($"The frames are {w} by {h} pixels and the sprite is {target.Width} by {target.Height}; replace the frames to take the new size.");
        var import = new FramesImportCommand(sprite, FramePicture.ToPngs(frames, maxPngBytes), replace);
        // a mask per frame: the added frames get masks of their own, the masks of the old frames stay
        if (!replace) return RecalcMaskCommand.PerFrame(target) ? new GroupCommand([import, new RecalcMaskCommand(sprite, onlyMisfits: true, matchFrames: true)]) : import;
        // frames of the sprite's size keep its box: only the masks are read from the new pictures
        return same ? new GroupCommand([import, new RecalcMaskCommand(sprite, matchFrames: true)]) : new GroupCommand([import, .. (change ?? SpriteSizeChange.Default).Follow(target, w, h, frames.Count)]);
    }

    private GameMakerSprite Find(GameMakerData data) => data.Sprites.FirstOrDefault(s => s?.Name?.Content == sprite) ?? throw new InvalidOperationException($"Sprite '{sprite}' does not exist.");

    public override void Apply(GameMakerData data)
    {
        var target = Find(data);
        _before = [.. target.Textures];
        if (_added.Count > 0)
        {
            // a redo: the same items and pages, which later edits point at
            foreach (var item in _added) SpriteTemplate.PutBack(data, item);
        }
        else
        {
            try
            {
                foreach (var picture in pictures) _added.Add(AddPicture(data, picture));
            }
            catch
            {
                TakeOut(data);
                _added = [];
                throw;
            }
        }

        if (replace) target.Textures.Clear();
        foreach (var item in _added) target.Textures.Add(new GameMakerSprite.TextureEntry { Texture = item });
    }

    private static GameMakerTexturePageItem AddPicture(GameMakerData data, byte[] picture)
    {
        using var image = ReplaceFrameCommand.ReadPicture(picture);
        return SpriteTemplate.AddItem(data, image);
    }

    // The last page added goes first: a page leaves the end of its group's list. The items are kept for a redo.
    private void TakeOut(GameMakerData data)
    {
        foreach (var item in Enumerable.Reverse(_added)) SpriteTemplate.RemoveItem(data, item);
    }

    public override void Revert(GameMakerData data)
    {
        var target = Find(data);
        target.Textures.Clear();
        foreach (var entry in _before) target.Textures.Add(entry);
        TakeOut(data);
    }
}
#pragma warning restore CA1001
