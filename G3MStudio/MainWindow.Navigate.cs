using Avalonia.Controls;
using G3MStudio.Core.Commands;
using G3MStudio.Core.Navigation;
using G3MStudio.Core.Notifications;
using G3MStudio.Localization;

namespace G3MStudio;

/// <summary>Go to Object and Go to Sprite: the links from what is selected in front to the resource it uses.</summary>
public sealed partial class MainWindow
{
    public void GoToObject()
    {
        if (FrontRoomPreview()?.ObjectTarget is { } key) OpenEntry(key);
        else Notify(NotificationLevel.Info, Loc.Current["link.noTarget"]);
    }

    public void GoToSprite()
    {
        if (SpriteTarget() is { } key) OpenEntry(key);
        else Notify(NotificationLevel.Info, Loc.Current["link.noTarget"]);
    }

    /// <summary>The sprite or tile set of the selection of the room in front, else of the object in front (its tab, else the Explorer row).</summary>
    private string? SpriteTarget()
    {
        if (FrontRoomPreview() is { } room) return room.SpriteTarget;
        var key = Docking.ActiveTabId is { } id ? Docking.Tabs.Get(id)?.Key : null;
        return Workspaces.Current is { } workspace && (key ?? Explorer.SelectedKey) is { } of ? ResourceLinks.SpriteKeyOf(workspace, of) : null;
    }

    /// <summary>Turns Go to Object and Go to Sprite on while what is in front has something to go to.</summary>
    private void UpdateNavigationContext()
    {
        Registry?.SetContext(AppCommands.InstanceSelected, FrontRoomPreview()?.ObjectTarget is not null);
        Registry?.SetContext(AppCommands.SpriteLinked, SpriteTarget() is not null);
    }

    private static readonly string[] GoItems = ["go.object", "go.sprite"];

    /// <summary>The Go to items of the menu of the room or code in front, only the ones that apply.</summary>
    private List<Control> NavigationItems() => [.. GoItems.Where(id => Registry.IsEnabled(Registry.Get(id))).Select(RegistryItem)];

    /// <summary>The Go to Sprite item of a menu opened for one entry (an object): it opens the sprite of that object whatever is in front.</summary>
    private MenuItem? SpriteItem(string key)
    {
        if (Workspaces.Current is not { } workspace || ResourceLinks.SpriteKeyOf(workspace, key) is not { } sprite) return null;
        var item = RegistryItem("go.sprite");
        item.Command = null;
        item.Click += (_, _) => OpenEntry(sprite);
        return item;
    }
}
