using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MStudio.Core.Workspace;
using static G3MLib.DataFile.Models.GameMakerRoom;

namespace G3MStudio.Core.Navigation;

/// <summary>Where a reference leads: the Explorer key of the object of an instance, the sprite of a thing, and whether a key still names an entry.</summary>
public static class ResourceLinks
{
    public static string? ObjectKeyOf(GameObject instance) => NamedKey("objects", instance.ObjectDefinition);

    /// <summary>The sprite an instance (through its object), an object, a layer, a sprite element or an emitter shows; the tile set of a tile layer. Unlike <see cref="PictureRefs"/> a sprite without pictures still leads to its tab.</summary>
    public static string? SpriteKeyOf(object? thing) => thing switch
    {
        GameObject { ObjectDefinition: { } definition } => SpriteKeyOf(definition),
        GameMakerGameObject { Sprite: { } sprite } => NamedKey("sprites", sprite),
        Layer { TilesData.Background: { } set } => NamedKey("tileSets", set),
        Layer { BackgroundData.Sprite: { } sprite } => NamedKey("sprites", sprite),
        SpriteInstance { Sprite: { } sprite } => NamedKey("sprites", sprite),
        _ => PictureRefs.KeyOf(thing),
    };

    /// <summary>The sprite of the object an Explorer key names, so an object tab or row can lead to its sprite.</summary>
    public static string? SpriteKeyOf(Workspace.Workspace workspace, string key) =>
        ResourceTypes.SplitKey(key) is ("objects", var name) && workspace.Data.GameObjects.FirstOrDefault(o => o?.Name?.Content == name) is { } definition ? SpriteKeyOf(definition) : null;

    /// <summary>False when the key names a resource the data file does not have (deleted, renamed). Entries without a name of their own count as present.</summary>
    public static bool Exists(Workspace.Workspace workspace, string key)
    {
        if (ResourceTypes.SplitKey(key) is not var (type, name) || ResourceTypes.All.FirstOrDefault(t => t.Key == type) is not { } resourceType) return false;
        if (resourceType.IsData || type == "general") return true;
        return resourceType.Items(workspace.Data)?.Any(item => ResourceTypes.NameOf(item) == name) == true;
    }

    private static string? NamedKey(string type, GameMakerNamedResource? resource) => resource?.Name?.Content is { Length: > 0 } name ? ResourceTypes.KeyOf(type, name) : null;
}
