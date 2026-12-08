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
    /// mask per frame gets one mask a frame again, read from the new pictures (inside the kept box when the collision is kept).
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
        if ((x, y) != (0, 0)) yield return new SpriteOriginCommand(name, sprite.OriginX + x, sprite.OriginY + y);
        if (KeepCollision)
        {
            var (ax, ay) = Anchors;
            yield return new MaskResizeCommand(name, oldWidth, oldHeight, false, ax, ay);
            if (recount) yield return new RecalcMaskCommand(name, matchFrames: true);
            yield break;
        }

        yield return Set("MarginLeft", 0);
        yield return Set("MarginTop", 0);
        yield return Set("MarginRight", width - 1);
        yield return Set("MarginBottom", height - 1);
        yield return new RecalcMaskCommand(name, matchFrames: true);
    }
}
