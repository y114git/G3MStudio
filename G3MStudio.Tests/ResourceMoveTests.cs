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

    [Fact]
    public async Task ASecondMoveWhileOneAsksIsDroppedAndAnEditMeanwhileChecksAgain()
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir, objects: 3);
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            var answers = new List<TaskCompletionSource<bool>>();
            window.Confirmer = (_, _) =>
            {
                var answer = new TaskCompletionSource<bool>();
                answers.Add(answer);
                return answer.Task;
            };
            async Task Asked(int count)
            {
                for (var i = 0; i < 300 && answers.Count < count; i++)
                {
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    await Task.Delay(10, TestContext.Current.CancellationToken);
                }

                Assert.Equal(count, answers.Count);
            }

            try
            {
                await window.OpenAsync(path);
                var workspace = window.Workspaces.Current!;
                var first = window.MoveResourceAsync(workspace, "objects", "obj_0", 1);
                await Asked(1);
                Assert.False(await window.MoveResourceAsync(workspace, "objects", "obj_0", 1));

                workspace.Edit(new ResourceMoveCommand("objects", "obj_2", -1)); // obj_0,obj_2,obj_1 while the question is open
                answers[0].SetResult(true);
                await Asked(2);
                answers[1].SetResult(true);
                Assert.True(await first);
                Assert.Equal("obj_2,obj_0,obj_1", Order(workspace.Data));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task AMoveReadsTheTextOfAnOpenCodeTabAndWaitsForNoSave()
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir, objects: 3, withCode: true);
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            window.Confirmer = (_, _) => Task.FromResult(true);
            try
            {
                await window.OpenAsync(path);
                var workspace = window.Workspaces.Current!;

                // While the file is being saved the move is refused, not queued behind edits it did not check.
                workspace.HoldEdits();
                Assert.False(await window.MoveResourceAsync(workspace, "objects", "obj_0", 1));
                workspace.ReleaseEdits();
                Assert.Equal("obj_0,obj_1,obj_2", Order(workspace.Data));

                // Text typed in a code tab and not applied yet holds the ID of obj_1.
                window.Docking.OpenTab("code", "code:gml_Script_probe", false);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                var code = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<G3MStudio.Editor.CodeEditorTab>().Single();
                await code.Ready;
                code.Editor.Document.Text = "instance_create_layer(0, 0, \"Instances\", 1);";
                Assert.False(await window.MoveResourceAsync(workspace, "objects", "obj_0", 1));
                Assert.Equal("obj_0,obj_1,obj_2", Order(workspace.Data));
            }
            finally { window.Close(); }
        });
    }
}
