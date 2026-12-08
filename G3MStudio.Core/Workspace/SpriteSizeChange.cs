using System.Globalization;
using G3MLib.DataFile.Models;
using G3MStudio.Core.Settings;

namespace G3MStudio.Core.Workspace;

/// <summary>
/// What a sprite does when its pictures take another size. The old art sits on the new picture at <see cref="Anchor"/> and the origin moves with it, so the art stays where
/// the game draws it. <see cref="KeepCollision"/> moves the box (its mode stays) and the mask bits with the art, so the game collides as before; otherwise the box becomes the
/// whole new picture and the masks are read from the new pixels.
/// </summary>
public sealed record SpriteSizeChange(bool KeepCollision, SizeAnchor Anchor)
{
    /// <summary>The safe choice for game logic: the collision stays, and the feet of a character stay on the origin.</summary>
    public static readonly SpriteSizeChange Default = new(true, SizeAnchor.BottomCenter);

    /// <summary>The sprites whose origin is locked in the sprite editor: their origin stays where it is.</summary>
    public IReadOnlyCollection<string> LockedOrigins { get; init; } = [];

    /// <summary>The saved choice; "ask" keeps the collision.</summary>
    public static SpriteSizeChange From(AppSettings settings) => new(settings.SizeCollision != SizeCollisionPolicy.Fit, settings.SizeAnchor);

    /// <summary>The anchor as the 0, 1 or 2 across and down that <see cref="ResizeSpec"/> and <see cref="MaskResizeCommand"/> take.</summary>
    public (int X, int Y) Anchors => Anchor switch
    {
        SizeAnchor.Center => (1, 1),
        SizeAnchor.TopLeft => (0, 0),
        _ => (1, 2),
    };

    /// <summary>Where a picture of one size goes on a picture of another, by the anchor.</summary>
    public (int X, int Y) Offset(int fromWidth, int fromHeight, int toWidth, int toHeight) => ((toWidth - fromWidth) * Anchors.X / 2, (toHeight - fromHeight) * Anchors.Y / 2);

    /// <summary>
    /// The edits that follow new frames of <paramref name="width"/> by <paramref name="height"/>: the sprite's size, the origin and the collision. They run after the frames
    /// changed (a fitted mask is read from them); undo brings back every value. With <paramref name="frames"/> new frames in place of a different number, a sprite with a
    /// mask per frame gets one mask a frame again: kept masks stay and the new slots are read from the new pictures. A full box always covers the whole new picture.
    /// </summary>
    public IEnumerable<EditCommand> Follow(GameMakerSprite sprite, int width, int height, int? frames = null)
    {
        var recount = frames is { } count && count != sprite.Textures.Count && RecalcMaskCommand.PerFrame(sprite);
        var name = sprite.Name?.Content ?? throw new InvalidOperationException("The sprite has no name.");
        var (oldWidth, oldHeight) = ((int)sprite.Width, (int)sprite.Height);
        var (x, y) = Offset(oldWidth, oldHeight, width, height);
        SetPropertyCommand Set(string path, int value) => new("sprites", name, path, value.ToString(CultureInfo.InvariantCulture));
        yield return Set("Width", width);
        yield return Set("Height", height);
        if ((x, y) != (0, 0) && !LockedOrigins.Contains(name)) yield return new SpriteOriginCommand(name, sprite.OriginX + x, sprite.OriginY + y);
        IEnumerable<EditCommand> WholeBox() => [Set("MarginLeft", 0), Set("MarginTop", 0), Set("MarginRight", width - 1), Set("MarginBottom", height - 1)];
        if (!KeepCollision)
        {
            foreach (var command in WholeBox()) yield return command;
            yield return new RecalcMaskCommand(name, matchFrames: true);
            yield break;
        }

        // the box and the mask bits move with the art; an automatic box moved with the art is the box of the moved art
        var (ax, ay) = Anchors;
        yield return new MaskResizeCommand(name, oldWidth, oldHeight, false, ax, ay);
        var full = (MaskMode)sprite.BBoxMode == MaskMode.Full;
        if (full)
            foreach (var command in WholeBox()) yield return command;
        // only the masks that no longer fit the box are read again, so the kept masks keep their shape
        if (full || recount) yield return new RecalcMaskCommand(name, onlyMisfits: true, matchFrames: true);
    }
}
