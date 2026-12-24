using G3MLib.DataFile;
using G3MLib.DataFile.References;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

public sealed class ReferenceCacheTests
{
    private static async Task<Workspace> Open(TempDir dir)
    {
        var path = TestData.WriteSample(dir, objects: 6, withCode: true);
        var userData = new UserData(dir.File("user"));
        return await new WorkspaceService(userData, RecentFiles.Load(userData)).OpenAsync(path, null, TestContext.Current.CancellationToken);
    }

    private static ReferenceIndex Index(Workspace workspace) => ReferenceCache.Of(workspace.Data).Get(workspace.Data, TestContext.Current.CancellationToken);

    // Every entry of every list of the model is a possible target: each has the same uses in the cached index as in a fresh one.
    private static void AssertSameAsFresh(Workspace workspace)
    {
        var cached = Index(workspace);
        var fresh = ReferenceIndex.Build(workspace.Data, TestContext.Current.CancellationToken);
        Assert.Equal(fresh.ReferenceCount, cached.ReferenceCount);
        var lists = typeof(G3MLib.DataFile.GameMakerData).GetProperties().Where(p => p.GetIndexParameters().Length == 0).Select(p => p.GetValue(workspace.Data)).OfType<System.Collections.IList>();
        foreach (var item in lists.SelectMany(l => l.Cast<object?>()).OfType<object>())
        {
            HashSet<Reference> expected = [.. fresh.FindUsages(item)], actual = [.. cached.FindUsages(item)];
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public async Task AnEditStopsABuildThatCanStartOver()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir);
        var references = ReferenceCache.Of(workspace.Data);
        var token = references.NextEdit;
        workspace.Edit(new RenameResourceCommand("objects", "obj_1", "renamed_1"));
        Assert.True(token.IsCancellationRequested);
        Assert.False(references.NextEdit.IsCancellationRequested);

        references.Invalidate();
        var edits = Task.Run(() => { for (var i = 0; i < 50; i++) using (workspace.Write()) { } }, TestContext.Current.CancellationToken);
        workspace.PrepareReferences(TestContext.Current.CancellationToken);
        await edits;
        Assert.True(references.IsBuilt);
        AssertSameAsFresh(workspace);

        references.Invalidate();
        Assert.ThrowsAny<OperationCanceledException>(() => workspace.PrepareReferences(new CancellationToken(true)));
    }

    [Fact]
    public async Task ARenameKeepsTheIndexAndItStillMatchesAFreshOne()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir);
        var first = Index(workspace);
        workspace.Edit(new RenameResourceCommand("objects", "obj_1", "renamed_1"));
        Assert.True(ReferenceCache.Of(workspace.Data).IsBuilt);
        Assert.Same(first, Index(workspace));
        AssertSameAsFresh(workspace);
        workspace.Undo();
        Assert.Same(first, Index(workspace));
        AssertSameAsFresh(workspace);
        workspace.Redo();
        AssertSameAsFresh(workspace);
    }

    [Fact]
    public async Task APropertyEditUpdatesTheIndexInPlace()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir);
        var first = Index(workspace);
        workspace.Edit(new SetPropertyCommand("objects", "obj_1", "ParentId", "objects:obj_2"));
        Assert.Same(first, Index(workspace));
        Assert.Contains(first.FindUsages(workspace.Data.GameObjects.ByName("obj_2")), r => r.OwnerName == "obj_1");
        AssertSameAsFresh(workspace);
        workspace.Undo();
        Assert.Same(first, Index(workspace));
        AssertSameAsFresh(workspace);
    }

    [Fact]
    public async Task ACodeEditThatAddsAndRemovesFunctionsUpdatesTheIndexInPlace()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir);
        // The first functions turn the plain script into a global one under a new name: the index is built again.
        workspace.Edit(new EditCodeCommand("gml_Script_probe", "function probe_a() { return obj_1; }\n"));
        AssertSameAsFresh(workspace);
        var first = Index(workspace);
        workspace.Edit(new EditCodeCommand("gml_GlobalScript_probe", "function probe_a() { return obj_1; }\nfunction probe_b() { var t = 2; return t + probe_a(); }\n"));
        Assert.Same(first, Index(workspace));
        AssertSameAsFresh(workspace);
        workspace.Edit(new EditCodeCommand("gml_GlobalScript_probe", "function probe_c() { return scr_1; }\n"));
        AssertSameAsFresh(workspace);
        workspace.Undo();
        AssertSameAsFresh(workspace);
        workspace.Undo();
        AssertSameAsFresh(workspace);
        workspace.Redo();
        Assert.Same(first, Index(workspace));
        AssertSameAsFresh(workspace);
        workspace.Undo();
        workspace.Undo();
        AssertSameAsFresh(workspace);
    }

    [Fact]
    public async Task AnEditThatDoesNotNameItsOwnersDropsTheIndex()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir);
        var first = Index(workspace);
        workspace.Edit(new ResourceListCommand("objects", ResourceListCommand.New, "obj_index_new"));
        Assert.False(ReferenceCache.Of(workspace.Data).IsBuilt);
        Assert.NotSame(first, Index(workspace));
        workspace.Undo();
        Assert.False(ReferenceCache.Of(workspace.Data).IsBuilt);
    }
}
