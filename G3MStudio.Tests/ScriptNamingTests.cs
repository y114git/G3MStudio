using G3MLib.DataFile;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Workspace;
using G3MStudio.Editor;

namespace G3MStudio.Tests;

/// <summary>A new script is a global script by default: its functions are called by plain name, and the scripts the compiler generates for them are child entries.</summary>
public sealed class ScriptNamingTests
{
    private static async Task<(Workspace Workspace, WorkspaceService Service, UserData User, string Path)> Open(TempDir dir)
    {
        var user = new UserData(dir.File("user"));
        var service = new WorkspaceService(user, RecentFiles.Load(user));
        var path = TestData.WriteSample(dir);
        return (await service.OpenAsync(path), service, user, path);
    }

    [Fact]
    public async Task AGlobalScriptWithAFunctionSavesReopensAndIsCalledByItsPlainName()
    {
        using var dir = new TempDir();
        var (workspace, service, user, path) = await Open(dir);
        workspace.History.Execute(ResourceTemplates.New(workspace.Data, "scripts", "mod_code", global: true));
        workspace.History.Execute(new EditCodeCommand("gml_GlobalScript_mod_code", "function mod_helper(a) { return a + 1; }"));
        workspace.History.Execute(ResourceTemplates.New(workspace.Data, "scripts", "mod_user", global: true));
        // A call of the plain name compiles from another entry.
        workspace.History.Execute(new EditCodeCommand("gml_GlobalScript_mod_user", "var n = mod_helper(2);"));

        var data = workspace.Data;
        Assert.Equal("gml_GlobalScript_mod_code", data.Scripts.ByName("mod_code")!.Code!.Name!.Content);
        var generated = data.Scripts.ByName("gml_Script_mod_helper")!;
        Assert.Equal("gml_GlobalScript_mod_code", generated.Code!.ParentEntry!.Name!.Content);
        Assert.Contains(data.GlobalInitScripts, g => g.Code.Name.Content == "gml_GlobalScript_mod_code");
        Assert.Contains(data.Functions, f => f.Name.Content == "gml_Script_mod_helper");

        // Completion, colours and Go to Definition know the plain name only.
        var names = GmlNames.Completions(workspace)().Select(n => n.Key).ToHashSet();
        Assert.Contains("mod_helper", names);
        Assert.DoesNotContain("gml_Script_mod_helper", names);
        Assert.Equal("Function", GmlNames.For(workspace)("mod_helper"));
        Assert.Null(GmlNames.For(workspace)("gml_Script_mod_helper"));
        Assert.Equal(ResourceTypes.KeyOf("code", "gml_GlobalScript_mod_code"), GmlNames.Definitions(workspace)("mod_helper"));
        Assert.Contains("mod_helper", GmlNames.GameFunctionNames(workspace));

        // A new function shows up after the next edit, and a removed script takes its names with it.
        workspace.History.Execute(new EditCodeCommand("gml_GlobalScript_mod_code", "function mod_helper(a) { return a + 1; }\nfunction mod_other() {}"));
        Assert.Contains("mod_other", GmlNames.Completions(workspace)().Select(n => n.Key));

        Assert.True((await workspace.SaveAsync(new SavePipeline(user), cancellationToken: TestContext.Current.CancellationToken)).Saved);
        service.Close();
        var again = await new WorkspaceService(user, RecentFiles.Load(user)).OpenAsync(path, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Contains("mod_helper", GmlNames.Completions(again)().Select(n => n.Key));
        Assert.NotNull(again.Data.Scripts.ByName("gml_Script_mod_other"));
        Assert.Equal("gml_GlobalScript_mod_user", again.Data.Scripts.ByName("mod_user")!.Code!.Name!.Content);
    }

    [Fact]
    public async Task TheOldKindStillCompilesSavesAndReloads()
    {
        using var dir = new TempDir();
        var (workspace, service, user, path) = await Open(dir);
        workspace.History.Execute(ResourceTemplates.New(workspace.Data, "scripts", "old_kind"));
        workspace.History.Execute(new EditCodeCommand("gml_Script_old_kind", "return 1;"));
        Assert.Equal("gml_Script_old_kind", workspace.Data.Scripts.ByName("old_kind")!.Code!.Name!.Content);
        Assert.DoesNotContain(workspace.Data.GlobalInitScripts, g => g.Code!.Name!.Content!.Contains("old_kind", StringComparison.Ordinal));
        Assert.Equal("Function", GmlNames.For(workspace)("old_kind"));
        Assert.True((await workspace.SaveAsync(new SavePipeline(user), cancellationToken: TestContext.Current.CancellationToken)).Saved);
        service.Close();
        var again = await new WorkspaceService(user, RecentFiles.Load(user)).OpenAsync(path, cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(again.Data.Scripts.ByName("old_kind"));
    }

    [Fact]
    public async Task UndoOfANewGlobalScriptRemovesItsStartEntryAndTheNameCannotBeUsedTwice()
    {
        using var dir = new TempDir();
        var (workspace, service, _, _) = await Open(dir);
        var starts = workspace.Data.GlobalInitScripts.Count;
        workspace.History.Execute(ResourceTemplates.New(workspace.Data, "scripts", "twice", global: true));
        Assert.Equal(starts + 1, workspace.Data.GlobalInitScripts.Count);
        Assert.Throws<UnusualNameException>(() => ResourceTemplates.New(workspace.Data, "scripts", "twice").Apply(workspace.Data));
        workspace.History.Undo();
        Assert.Equal(starts, workspace.Data.GlobalInitScripts.Count);
        Assert.Null(workspace.Data.Code.ByName("gml_GlobalScript_twice"));
        service.Close();
    }

    [Fact]
    public async Task TheGeneratedScriptOfAGlobalFunctionIsAChildEntryLikeItsCode()
    {
        using var dir = new TempDir();
        var (workspace, service, _, _) = await Open(dir);
        workspace.History.Execute(ResourceTemplates.New(workspace.Data, "scripts", "kids", global: true));
        workspace.History.Execute(new EditCodeCommand("gml_GlobalScript_kids", "function kid() {}"));
        var generated = workspace.Data.Scripts.ByName("gml_Script_kid")!;
        Assert.Equal(ChildEntryKind.Inner, ChildEntries.KindOf(generated));
        Assert.Equal(ChildEntryKind.Inner, ChildEntries.KindOf(generated.Code));
        Assert.Null(ChildEntries.KindOf(workspace.Data.Scripts.ByName("kids")));
        var hide = new AppSettings { ExplorerInnerFunctions = EntryVisibility.Hide };
        Assert.Equal(EntryVisibility.Hide, ChildEntries.VisibilityOf(generated, hide));
        Assert.Equal(EntryVisibility.Dim, ChildEntries.VisibilityOf(generated, new AppSettings()));
        Assert.True(new AppSettings().NewScriptGlobal);
        service.Close();
    }
}
