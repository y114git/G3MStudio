using G3MLib.DataFile.Compiler;
using G3MStudio.Core.Workspace;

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
}
