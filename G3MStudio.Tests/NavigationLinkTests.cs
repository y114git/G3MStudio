using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MStudio.Core.Commands;
using G3MStudio.Core.Navigation;
using G3MStudio.Core.Workspace;
using G3MStudio.Editor;
using static G3MLib.DataFile.Models.GameMakerRoom;

namespace G3MStudio.Tests;

/// <summary>The links from a room instance to its object and sprite, and the check that a key still names an entry.</summary>
public sealed class NavigationLinkTests
{
#pragma warning disable CA2000 // model objects owned by the data model of the test
    private static GameObject Instance(GameMakerData data, bool withSprite)
    {
        data.GameObjects[0].Sprite = withSprite ? new GameMakerSprite { Name = data.Strings.MakeString("spr_link", out _), Width = 16, Height = 8 } : null;
        return new GameObject { InstanceID = 100001, ScaleX = 1, ScaleY = 1, ObjectDefinition = data.GameObjects[0] };
    }

    private static async Task<Workspace> OpenAsync(TempDir dir)
    {
        var userData = new UserData(dir.File("user"));
        return await new WorkspaceService(userData, RecentFiles.Load(userData)).OpenAsync(TestData.WriteSample(dir, objects: 1), cancellationToken: TestContext.Current.CancellationToken);
    }

    [Fact]
    public void AnInstanceLeadsToItsObjectAndTheSpriteOfThatObject()
    {
        using var data = TestData.Create();
        var instance = Instance(data, true);
        var name = data.GameObjects[0].Name.Content!;
        Assert.Equal(ResourceTypes.KeyOf("objects", name), ResourceLinks.ObjectKeyOf(instance));
        Assert.Equal(ResourceTypes.KeyOf("sprites", "spr_link"), ResourceLinks.SpriteKeyOf(instance));
        Assert.Null(ResourceLinks.SpriteKeyOf(Instance(data, false)));
        Assert.Null(ResourceLinks.ObjectKeyOf(new GameObject()));
    }

    [Fact]
    public async Task AKeyThatNamesNoEntryIsReportedMissingAndAnObjectRowLeadsToItsSprite()
    {
        using var dir = new TempDir();
        using var workspace = await OpenAsync(dir);
        var objectName = workspace.Data.GameObjects[0].Name.Content!;
        Assert.True(ResourceLinks.Exists(workspace, ResourceTypes.KeyOf("objects", objectName)));
        Assert.False(ResourceLinks.Exists(workspace, ResourceTypes.KeyOf("objects", "obj_gone")));
        Assert.False(ResourceLinks.Exists(workspace, "not a key"));
        Assert.Null(ResourceLinks.SpriteKeyOf(workspace, ResourceTypes.KeyOf("objects", "obj_gone")));
        Instance(workspace.Data, true);
        Assert.Equal(ResourceTypes.KeyOf("sprites", "spr_link"), ResourceLinks.SpriteKeyOf(workspace, ResourceTypes.KeyOf("objects", objectName)));
    }

    [Fact]
    public async Task TheInspectorButtonsShowOnlyForOneInstanceAndOpenItsObjectAndSprite()
    {
        using var dir = new TempDir();
        using var workspace = await OpenAsync(dir);
        var instance = Instance(workspace.Data, true);
        var opened = new List<string>();
        await HeadlessApp.Run(() =>
        {
            var inspector = new InstanceInspector(workspace, "rm", goTo: opened.Add);
            Button Find(string name) => inspector.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == name);
            inspector.Show([]);
            Assert.False(Find("InstanceGoObject").IsVisible);
            Assert.False(Find("InstanceGoSprite").IsVisible);
            inspector.Show([instance, instance]);
            Assert.False(Find("InstanceGoObject").IsVisible);
            inspector.Show([instance]);
            Find("InstanceGoObject").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Find("InstanceGoSprite").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal([ResourceTypes.KeyOf("objects", workspace.Data.GameObjects[0].Name.Content!), ResourceTypes.KeyOf("sprites", "spr_link")], opened);
            Instance(workspace.Data, false);
            inspector.Show([instance]);
            Assert.True(Find("InstanceGoObject").IsVisible);
            Assert.False(Find("InstanceGoSprite").IsVisible);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void TheGoToCommandsHaveTheirOwnShortcutsAndWorkOnlyWhereTheyApply()
    {
        var registry = AppCommands.Create(new FakeShell());
        Assert.Equal("Ctrl+F12", registry.Get("go.object").Shortcut);
        Assert.Equal("Alt+Shift+F12", registry.Get("go.sprite").Shortcut);
        Assert.False(registry.IsEnabled(registry.Get("go.object")));
        registry.SetContext(AppCommands.InstanceSelected, true);
        Assert.True(registry.IsEnabled(registry.Get("go.object")));
        Assert.False(registry.IsEnabled(registry.Get("go.sprite")));
    }
}
