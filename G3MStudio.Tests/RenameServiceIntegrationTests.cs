using Avalonia.Threading;
using G3MLib.DataFile.Compiler;
using G3MStudio.Core.Workspace;
using G3MStudio.Editor;
using G3MStudio.Localization;

namespace G3MStudio.Tests;

/// <summary>Renames that go through G3MLib's rename service: names in the name tables, and swaps in one undo step.</summary>
public sealed class RenameServiceIntegrationTests
{
    [Fact]
    public void AFunctionRenameChangesTheNameTablesAndUndoRestoresThemByteForByte()
    {
        using var data = TestData.Create(1, true);
        var group = new CodeImportGroup(data);
        group.QueueReplace("gml_GlobalScript_lib", "function foo() { return 1; }\nfunction bar() { return foo() + 2; }\n");
        group.Import();
        var original = TestData.Bytes(data);
        var history = new EditHistory(data);

        Assert.Null(RenameNameCommand.Refusal(data, RenameNameCommand.Function, "foo", "baz"));
        history.Execute(new RenameNameCommand(RenameNameCommand.Function, "foo", "baz"));
        Assert.Contains("return baz() + 2", CodeText.Decompile(data, "gml_GlobalScript_lib"), StringComparison.Ordinal);
        Assert.Single(history.Items);

        history.Undo();
        Assert.Equal(original, TestData.Bytes(data));
        Assert.NotNull(RenameNameCommand.Refusal(data, RenameNameCommand.Function, "foo", "bar")); // a taken name is refused
    }

    [Fact]
    public void TwoResourcesSwapNamesAsOneUndoStep()
    {
        using var data = TestData.Create(2);
        var history = new EditHistory(data);
        var original = TestData.Bytes(data);
        var steps = new[] { new RenameStep("objects", "obj_0", "obj_1", null), new RenameStep("objects", "obj_1", "obj_0", null) };

        history.Execute(BulkRename.Command(steps)!);
        Assert.Equal(["obj_1", "obj_0"], data.GameObjects.Select(o => o.Name.Content));
        Assert.Single(history.Items);

        history.Undo();
        Assert.Equal(original, TestData.Bytes(data));
        history.Redo();
        Assert.Equal(["obj_1", "obj_0"], data.GameObjects.Select(o => o.Name.Content));
    }

    [Fact]
    public void ABatchPlanLetsAChainReuseANameAnotherRenameGivesUp()
    {
        (string, string)[] items = [("objects", "obj_0"), ("objects", "obj_1")];
        var plan = BulkRename.Plan(items, new(RenameMode.Replace, "obj_0", "obj_1"), (_, n) => n == "obj_1");
        Assert.Equal(BulkRename.Taken, plan[0].Problem); // obj_1 is not renamed, so it stays taken
    }

    [Fact]
    public async Task WhenTheNameTablesRefuseTheNewNameThePreviewSaysTheUndecompilableEntriesKeepTheOldName()
    {
        using var dir = new TempDir();
        using var workspace = await CodeIntelUiTests.Open(dir);
        workspace.Edit(new EditCodeCommand("gml_Script_probe", "global.hp = 1;\nglobal.life = 2;\n"));
        var lines = CodeText.Disassemble(workspace.Data, "gml_Script_probe").Split('\n').ToList();
        lines.Insert(lines.FindIndex(l => l.Length > 0 && l[0] is not (':' or ';')), "add.i.i");
        workspace.Edit(new EditAssemblyCommand("gml_Script_probe", string.Join('\n', lines)));

        var plan = await CodeRename.PlanAsync(workspace, "hp", "life", true, TestContext.Current.CancellationToken);
        Assert.Null(plan.Direct);
        Assert.Equal(1, plan.Unreadable);
        Assert.Contains(Loc.Current.Format("code.rename.skipped", ("count", 1)), CodeRenameDialog.Describe(plan), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARenameAcrossCodeGoesThroughTheNameTablesWhenAnEntryCannotBeDecompiledAndUndoRestoresTheBytes()
    {
        using var dir = new TempDir();
        using var workspace = await CodeIntelUiTests.Open(dir);
        workspace.Edit(new EditCodeCommand("gml_Script_probe", "global.hp = 1;\n"));
        // An add with nothing on the stack: the assembler takes it, the decompiler does not.
        var lines = CodeText.Disassemble(workspace.Data, "gml_Script_probe").Split('\n').ToList();
        lines.Insert(lines.FindIndex(l => l.Length > 0 && l[0] is not (':' or ';')), "add.i.i");
        workspace.Edit(new EditAssemblyCommand("gml_Script_probe", string.Join('\n', lines)));
        Assert.ThrowsAny<Exception>(() => CodeText.Decompile(workspace.Data, "gml_Script_probe"));
        var before = TestData.Bytes(workspace.Data);

        var plan = await CodeRename.PlanAsync(workspace, "hp", "life", true, TestContext.Current.CancellationToken);
        Assert.NotNull(plan.Direct);
        Assert.Equal(1, plan.Unreadable);
        Assert.Empty(plan.Changes);
        workspace.Edit(CodeRename.ToCommand(plan));
        var after = CodeText.Disassemble(workspace.Data, "gml_Script_probe");
        Assert.Contains("life", after, StringComparison.Ordinal);
        Assert.DoesNotContain("hp", after, StringComparison.Ordinal);

        workspace.Undo();
        Assert.Equal(before, TestData.Bytes(workspace.Data));
    }

    [Fact]
    public async Task ASwapKeepsEachOpenTabOnItsResourceAndUndoPutsThemBack()
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir, objects: 2);
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                await window.OpenAsync(path);
                var first = window.Docking.OpenTab("resource", "objects:obj_0", false)!.Id;
                var second = window.Docking.OpenTab("resource", "objects:obj_1", false)!.Id;
                Dispatcher.UIThread.RunJobs();
                string Key(string id) => window.Docking.Tabs.Tabs.Single(t => t.Id == id).Key;

                window.Workspaces.Current!.Edit(new RenameResourcesCommand([new("objects", "obj_0", "obj_1"), new("objects", "obj_1", "obj_0")]));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(("objects:obj_1", "objects:obj_0"), (Key(first), Key(second)));

                window.Registry.Execute("edit.undo");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(("objects:obj_0", "objects:obj_1"), (Key(first), Key(second)));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void ASwapKeepsALiteralOfAnOldNameWhenStringsAreNotRenamed()
    {
        using var data = TestData.Create(2, true);
        var history = new EditHistory(data);
        history.Execute(new EditCodeCommand("gml_Script_probe", "return \"obj_0\";"));
        var original = TestData.Bytes(data);

        history.Execute(new RenameResourcesCommand([new("objects", "obj_0", "obj_1"), new("objects", "obj_1", "obj_0")], renameStrings: false));
        Assert.Equal(["obj_1", "obj_0"], data.GameObjects.Select(o => o.Name.Content));
        Assert.Contains("\"obj_0\"", CodeText.Decompile(data, "gml_Script_probe"), StringComparison.Ordinal);

        history.Undo();
        Assert.Equal(original, TestData.Bytes(data));
        history.Redo();
        Assert.Contains("\"obj_0\"", CodeText.Decompile(data, "gml_Script_probe"), StringComparison.Ordinal);
        Assert.Equal("0", EditCommand.Create(RenameResourcesCommand.Name, history.Items[^1].Args).Args["strings"]);
    }

    [Fact]
    public void ASwapOfObjectsThatShareACollisionEventNameIsOneUndoStep()
    {
        using var data = TestData.Create(2);
        data.GameObjects[0].EventHandlerFor(G3MLib.DataFile.Models.EventType.Collision, 1u, data).Name.Content = "gml_Object_obj_0_Collision_obj_1_0";
        var history = new EditHistory(data);
        var original = TestData.Bytes(data);

        history.Execute(new RenameResourcesCommand([new("objects", "obj_0", "obj_1"), new("objects", "obj_1", "obj_0")]));
        Assert.Equal(["obj_1", "obj_0"], data.GameObjects.Select(o => o.Name.Content));
        Assert.Contains(data.Code, c => c.Name.Content == "gml_Object_obj_1_Collision_obj_0_0");

        history.Undo();
        Assert.Equal(original, TestData.Bytes(data));
    }
}
