using G3MLib.DataFile.Models;
using G3MStudio.Core.Navigation;
using static G3MLib.DataFile.Models.GameMakerRoom;

namespace G3MStudio.Editor;

/// <summary>The links of the room editor: from the selected instance to its object and sprite, from a layer to its tile set or sprite.</summary>
public sealed partial class RoomPreview
{
    /// <summary>A link was used: the Explorer key to open.</summary>
    public event Action<string>? GoToRequested;

    /// <summary>Find uses of a tile was chosen in the palette: the tile set and the tile index.</summary>
    public event Action<GameMakerBackground, int>? FindTileRequested;

    /// <summary>The selection or the selected layer changed, so what Go to Object and Go to Sprite lead to changed.</summary>
    public event Action? PickChanged;

    /// <summary>The tooltip of a command with its live shortcut (the window knows the keymap).</summary>
    public Func<string, string>? ShortcutTip { get; set; }

    public string? ObjectTarget => View.Selection.Count == 1 && View.Selection.First() is GameObject instance ? ResourceLinks.ObjectKeyOf(instance) : null;

    /// <summary>The sprite of the one selected instance or element, else the tile set or sprite of the layer being painted or selected.</summary>
    public string? SpriteTarget => View.Selection.Count switch { 0 => ResourceLinks.SpriteKeyOf(View.TileLayer ?? _layers?.Selected), 1 => ResourceLinks.SpriteKeyOf(View.Selection.First()), _ => null };

    public void GoToObject()
    {
        if (ObjectTarget is { } key) GoToRequested?.Invoke(key);
    }

    public void GoToSprite()
    {
        if (SpriteTarget is { } key) GoToRequested?.Invoke(key);
    }
}
