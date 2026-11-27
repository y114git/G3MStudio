using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

public sealed class CodeSearchCacheTests
{
    [Fact]
    public async Task ARepeatedSearchSeesEditsAndUndoInsteadOfCachedText()
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir, objects: 1, withCode: true);
        var userData = new UserData(dir.File("user"));
        using var workspace = await new WorkspaceService(userData, RecentFiles.Load(userData)).OpenAsync(path, cancellationToken: TestContext.Current.CancellationToken);
        var ct = TestContext.Current.CancellationToken;
        var one = new CodeSearchOptions("return 1");
        var two = new CodeSearchOptions("return 2");

        var first = await CodeSearch.RunAsync(workspace, one, cancellationToken: ct);
        var again = await CodeSearch.RunAsync(workspace, one, cancellationToken: ct); // from the cache
        Assert.Equal(first.Hits.Select(h => (h.Entry, h.Line, h.Text)), again.Hits.Select(h => (h.Entry, h.Line, h.Text)));
        Assert.Contains(again.Hits, h => h.Entry == "gml_Script_probe");

        workspace.Edit(new EditCodeCommand("gml_Script_probe", "return 2;"));
        Assert.Empty((await CodeSearch.RunAsync(workspace, one, cancellationToken: ct)).Hits);
        Assert.Contains((await CodeSearch.RunAsync(workspace, two, cancellationToken: ct)).Hits, h => h.Entry == "gml_Script_probe");

        workspace.Undo();
        Assert.Contains((await CodeSearch.RunAsync(workspace, one, cancellationToken: ct)).Hits, h => h.Entry == "gml_Script_probe");
        CodeSearch.Forget(workspace);
        Assert.Contains((await CodeSearch.RunAsync(workspace, one, cancellationToken: ct)).Hits, h => h.Entry == "gml_Script_probe");
    }
}
