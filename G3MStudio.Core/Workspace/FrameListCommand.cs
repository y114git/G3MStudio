using G3MLib.DataFile;
using G3MLib.DataFile.Models;

namespace G3MStudio.Core.Workspace;

#pragma warning disable CA1001 // the entry belongs to the sprite or is put back into it; the model disposes it
/// <summary>
/// Adds a copy of a sprite frame after it, or removes a frame. A copy shares the picture of the frame it came from. Removing the last frame is a refusal the owner may overrule.
/// A sprite with a precise mask per frame gets a copy of the frame's mask (an empty slot gets an empty mask), or loses it with the frame, so it keeps one mask a frame.
/// </summary>
public sealed class FrameListCommand(string sprite, string operation, int frame, bool force = false) : EditCommand
{
    public const string Name = "frameList";
    public const string Duplicate = "duplicate";
    public const string Remove = "remove";

    private GameMakerSprite.TextureEntry? _entry;
    private GameMakerSprite.MaskEntry[]? _masks; // the mask list before a per-frame sprite changed, so undo puts the same slots back

    /// <summary>
    /// One undoable step that puts an empty frame of the sprite's size after <paramref name="after"/>; the sprite editor and the image editor both add frames through it.
    /// With a mask per frame the new frame gets an empty mask, so a frame that shows nothing collides with nothing.
    /// </summary>
    public static EditCommand AddBlank(GameMakerSprite sprite, int after)
    {
        var name = sprite.Name.Content ?? "";
        var mask = PerFrameMasks(sprite)?.ElementAtOrDefault(after)?.Data;
        return new GroupCommand([new FrameListCommand(name, Duplicate, after), new FrameOwnPictureCommand(name, after + 1, FramePicture.ToPng(new PixelBuffer((int)Math.Max(1, sprite.Width), (int)Math.Max(1, sprite.Height))), (0, 0)),
            .. mask is null ? Array.Empty<EditCommand>() : [new ImportMaskCommand(name, after + 1, new byte[mask.Length])]]);
    }

    // The masks of a sprite that keeps one precise mask a frame, or null.
    private static System.Collections.ObjectModel.ObservableCollection<GameMakerSprite.MaskEntry>? PerFrameMasks(GameMakerSprite target) =>
        RecalcMaskCommand.PerFrame(target) && target.CollisionMasks.Count == target.Textures.Count ? target.CollisionMasks : null;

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
        var masks = PerFrameMasks(target);
        _masks = masks is null ? null : [.. masks];
        switch (operation)
        {
            case Duplicate:
                _entry = new GameMakerSprite.TextureEntry { Texture = target.Textures[frame].Texture };
                target.Textures.Insert(frame + 1, _entry);
#pragma warning disable CA2000 // the mask list owns the new entry
                masks?.Insert(frame + 1, masks[frame] is { Data: { } bytes } copied ? new GameMakerSprite.MaskEntry([.. bytes], copied.Width, copied.Height) : target.NewMaskEntry(data));
#pragma warning restore CA2000
                break;
            case Remove:
                if (target.Textures.Count < 2 && !force) throw new RiskyRefusalException("risky.lastFrameTitle", "risky.lastFrame", "The last frame of a sprite cannot be removed.");
                _entry = target.Textures[frame];
                target.Textures.RemoveAt(frame);
                if (masks is not null && target.Textures.Count > 0) masks.RemoveAt(frame);
                break;
            default:
                throw new InvalidDataException($"Unknown frame operation '{operation}'.");
        }
    }

    public override void Revert(GameMakerData data)
    {
        var target = Find(data);
        if (operation == Duplicate) target.Textures.RemoveAt(frame + 1);
        else target.Textures.Insert(frame, _entry ?? throw new InvalidOperationException("The frame was never removed."));
        if (_masks is null) return;
        target.CollisionMasks.Clear();
        foreach (var mask in _masks) target.CollisionMasks.Add(mask);
    }
}
#pragma warning restore CA1001
