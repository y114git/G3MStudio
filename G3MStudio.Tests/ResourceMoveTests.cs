using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

public sealed class ResourceMoveTests
{
    private static string Order(G3MLib.DataFile.GameMakerData data) => string.Join(",", data.GameObjects.Select(o => o.Name.Content));

    [Fact]
    public void AnEntryMovesOnePlaceAndBackAndStopsAtTheEnds()
    {
        using var data = TestData.Create(3);
        var history = new EditHistory(data);
        Assert.Equal("obj_0,obj_1,obj_2", Order(data));
        Assert.False(ResourceMoveCommand.CanMove(data, "objects", "obj_0", -1));
        Assert.False(ResourceMoveCommand.CanMove(data, "objects", "obj_2", 1));
        Assert.False(ResourceMoveCommand.CanMove(data, "strings", "x", 1)); // data types are not reordered
        Assert.True(ResourceMoveCommand.CanMove(data, "objects", "obj_1", -1));

        var command = new ResourceMoveCommand("objects", "obj_1", -1);
        history.Execute(command);
        Assert.Equal("obj_1,obj_0,obj_2", Order(data));
        history.Undo();
        Assert.Equal("obj_0,obj_1,obj_2", Order(data));
        history.Redo();
        Assert.Equal("obj_1,obj_0,obj_2", Order(data));

        // The journal rebuilds the same move from its arguments.
        var replay = EditCommand.Create(command.Kind, command.Args);
        history.Undo();
        replay.Apply(data);
        Assert.Equal("obj_1,obj_0,obj_2", Order(data));
        Assert.Throws<InvalidOperationException>(() => new ResourceMoveCommand("objects", "obj_1", -1).Apply(data));
    }

    [Fact]
    public void AnEntryMovesOntoAnotherPlaceOrAnEndKeepsItsReferencesAndUndoPutsTheOrderBack()
    {
        using var data = TestData.Create(4);
        var history = new EditHistory(data);
        var (parent, child) = (data.GameObjects[0], data.GameObjects[3]);
        child.ParentId = parent;

        Assert.Equal(["obj_0", "obj_1", "obj_2"], ResourceMoveCommand.Affected(data, "objects", "obj_0", 0, "obj_2"));
        Assert.False(ResourceMoveCommand.CanMoveTo(data, "objects", "obj_0", ResourceMoveCommand.Top));
        Assert.True(ResourceMoveCommand.CanMoveTo(data, "objects", "obj_0", ResourceMoveCommand.Bottom));
        Assert.Empty(ResourceMoveCommand.Affected(data, "objects", "obj_0", 0, "missing"));

        var command = ResourceMoveCommand.To("objects", "obj_0", "obj_2");
        history.Execute(command);
        Assert.Equal("obj_1,obj_2,obj_0,obj_3", Order(data));
        Assert.Same(parent, child.ParentId); // a reference is by object, so it follows the move
        history.Execute(ResourceMoveCommand.To("objects", "obj_3", ResourceMoveCommand.Top));
        Assert.Equal("obj_3,obj_1,obj_2,obj_0", Order(data));
        history.Undo();
        history.Undo();
        Assert.Equal("obj_0,obj_1,obj_2,obj_3", Order(data));
        Assert.Same(parent, child.ParentId);

        // The journal keeps the target too.
        EditCommand.Create(command.Kind, command.Args).Apply(data);
        Assert.Equal("obj_1,obj_2,obj_0,obj_3", Order(data));
    }

    [Fact]
    public async Task TheIdScanListsTheEntriesItCannotRead()
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir, objects: 3, withCode: true);
        var userData = new UserData(dir.File("user"));
        using var workspace = await new WorkspaceService(userData, RecentFiles.Load(userData)).OpenAsync(path, null, TestContext.Current.CancellationToken);
        workspace.Edit(new CodeEntryCommand("gml_Script_broken"));
        workspace.Edit(new EditAssemblyCommand("gml_Script_broken", "dup.v 5\npopz.v")); // the decompiler throws: the stack is empty

        var (uses, unread) = await AssetNumbersApply.FindIdUsesAsync(workspace, "objects", new HashSet<string>(["obj_1"]), TestContext.Current.CancellationToken);
        Assert.Empty(uses);
        Assert.Equal(["gml_Script_broken"], unread);
    }
}
