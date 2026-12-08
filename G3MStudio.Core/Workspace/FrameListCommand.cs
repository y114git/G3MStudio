using G3MLib.DataFile;
using G3MLib.DataFile.Models;

namespace G3MStudio.Core.Workspace;

#pragma warning disable CA1001 // the entry belongs to the sprite or is put back into it; the model disposes it
/// <summary>
/// Adds a copy of a sprite frame after it, or removes a frame. A copy shares the picture of the frame it came from. Removing the last frame is a refusal the owner may overrule.
/// A sprite with a precise mask per frame gets a copy of the frame's mask, or loses it with the frame, so it keeps one mask a frame.
/// </summary>
public sealed class FrameListCommand(string sprite, string operation, int frame, bool force = false) : EditCommand
{
    public const string Name = "frameList";
    public const string Duplicate = "duplicate";
    public const string Remove = "remove";

    private GameMakerSprite.TextureEntry? _entry;
    private GameMakerSprite.MaskEntry? _mask;

    /// <summary>One undoable step that puts an empty frame of the sprite's size after <paramref name="after"/>; the sprite editor and the image editor both add frames through it.</summary>
    public static EditCommand AddBlank(GameMakerSprite sprite, int after)
    {
        var name = sprite.Name.Content ?? "";
        return new GroupCommand([new FrameListCommand(name, Duplicate, after), new FrameOwnPictureCommand(name, after + 1, FramePicture.ToPng(new PixelBuffer((int)Math.Max(1, sprite.Width), (int)Math.Max(1, sprite.Height))), (0, 0))]);
    }

    public override string Kind => Name;

    public override string Editor => "sprites";

    public override IReadOnlyDictionary<string, string> Args { get; } = new Dictionary<string, string>
    {
        ["sprite"] = sprite,
        ["operation"] = operation,
        ["frame"] = frame.ToString(System.Globalization.CultureInfo.InvariantCulture),
    }.Concat(force ? [new KeyValuePair<string, string>("force", "1")] : []).ToDictionary();

    private GameMakerSprite Find(GameMakerData data) => data.Sprites.FirstOrDefault(s => s?.Name?.Content == sprite) ?? throw new InvalidOperationException($"Sprite '{sprite}' does not exist.");

    public override void Apply(GameMakerData data)
    {
        var target = Find(data);
        if (frame < 0 || frame >= target.Textures.Count) throw new InvalidOperationException($"Sprite '{sprite}' has no frame {frame}.");
        var masks = RecalcMaskCommand.PerFrame(target) && target.CollisionMasks.Count == target.Textures.Count ? target.CollisionMasks : null;
        _mask = null;
        switch (operation)
        {
            case Duplicate:
                _entry = new GameMakerSprite.TextureEntry { Texture = target.Textures[frame].Texture };
                target.Textures.Insert(frame + 1, _entry);
                if (masks?[frame] is { } copied) masks.Insert(frame + 1, _mask = new GameMakerSprite.MaskEntry([.. copied.Data ?? []], copied.Width, copied.Height));
                break;
            case Remove:
                if (target.Textures.Count < 2 && !force) throw new RiskyRefusalException("risky.lastFrameTitle", "risky.lastFrame", "The last frame of a sprite cannot be removed.");
                _entry = target.Textures[frame];
                target.Textures.RemoveAt(frame);
                if (masks is not null && target.Textures.Count > 0)
                {
                    _mask = masks[frame];
                    masks.RemoveAt(frame);
                }

                break;
            default:
                throw new InvalidDataException($"Unknown frame operation '{operation}'.");
        }
    }

    public override void Revert(GameMakerData data)
    {
        var target = Find(data);
        if (operation == Duplicate)
        {
            target.Textures.RemoveAt(frame + 1);
            if (_mask is not null) target.CollisionMasks.Remove(_mask);
        }
        else
        {
            target.Textures.Insert(frame, _entry ?? throw new InvalidOperationException("The frame was never removed."));
            if (_mask is not null) target.CollisionMasks.Insert(frame, _mask);
        }
    }
}
#pragma warning restore CA1001
