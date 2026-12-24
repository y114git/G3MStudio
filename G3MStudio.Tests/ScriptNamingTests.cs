using Avalonia.Threading;
using Avalonia.VisualTree;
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

    private const string Range = "function range(arg0)\n{\n    return arg0 * 2;\n}";

    private static string Called(GameMakerData data, string entry) => data.Code.ByName(entry)!.Instructions.Select(i => i.ValueFunction?.Name?.Content).First(n => n?.EndsWith("range", StringComparison.Ordinal) == true)!;

    [Fact]
    public void ANewGlobalScriptHoldsItsFunctionSoACallWrittenBeforeTheBodyReachesIt()
    {
        using var data = TestData.Create();
        ResourceTemplates.New(data, "scripts", "range", global: true).Apply(data);
        new CodeEntryCommand("gml_Script_caller").Apply(data);
        new EditCodeCommand("gml_Script_caller", "return range(5);").Apply(data);
        new EditCodeCommand("gml_GlobalScript_range", Range).Apply(data);
        Assert.Equal("gml_Script_range", Called(data, "gml_Script_caller"));
    }

    // What 1.2.2 made: an empty global script, called before its function was written.
    private static GameMakerData WithStaleCall()
    {
        var data = TestData.Create();
        new ResourceListCommand("scripts", ResourceListCommand.New, "range", global: true).Apply(data);
        new CodeEntryCommand("gml_Script_caller").Apply(data);
        new EditCodeCommand("gml_Script_caller", "return range(5);").Apply(data);
        Assert.Equal("range", Called(data, "gml_Script_caller"));
        return data;
    }

    [Fact]
    public void WritingTheFunctionPointsEarlierCallsAtItAndUndoPutsThemBack()
    {
        using var data = WithStaleCall();
        var functions = data.Functions.ToList();
        var edit = new EditCodeCommand("gml_GlobalScript_range", Range);
        edit.Apply(data);
        Assert.Equal("gml_Script_range", Called(data, "gml_Script_caller"));
        Assert.Null(data.Functions.ByName("range"));
        Assert.Contains(data.Code.ByName("gml_Script_caller"), edit.ChangedOwners!);
        Assert.Contains("range(5)", CodeText.Decompile(data, "gml_Script_caller"), StringComparison.Ordinal);
        edit.Revert(data);
        Assert.Equal("range", Called(data, "gml_Script_caller"));
        Assert.Equal(functions, data.Functions);
        edit.Apply(data);
        using var again = GameMakerIO.Read(new MemoryStream(TestData.Bytes(data)));
        Assert.Equal("gml_Script_range", Called(again, "gml_Script_caller"));
    }

    [Fact]
    public void RepairPointsTheCallsOfAFileSavedWithThemAtTheFunction()
    {
        using var data = WithStaleCall();
        var edit = new EditCodeCommand("gml_GlobalScript_range", Range);
        edit.Apply(data);
        // Back to the file 1.2.2 saved: the function exists, the call still names the script.
        var call = data.Code.ByName("gml_Script_caller")!.Instructions.First(i => i.ValueFunction is not null);
        call.ValueFunction = data.Functions.EnsureDefined("range", data.Strings);
        var repair = new RepairDataCommand();
        repair.Apply(data);
        Assert.Equal("gml_Script_range", Called(data, "gml_Script_caller"));
        Assert.Contains(repair.Repairs, r => r.Contains("1 calls", StringComparison.Ordinal));
        repair.Revert(data);
        Assert.Equal("range", Called(data, "gml_Script_caller"));
    }

    // The older file kind keeps a list of the locals of every entry; the newer one has none.
    private static GameMakerData WithPlainScript(string name, bool locals)
    {
        var data = TestData.Create();
        if (locals) (data.GeneralInfo.Major, data.GeneralInfo.Minor) = (2023, 6);
        else data.FORM.FUNC.CodeLocals = null!;
        ResourceTemplates.New(data, "scripts", name).Apply(data);
        new CodeEntryCommand("gml_Script_caller").Apply(data);
        return data;
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void APlainScriptThatDeclaresItsFunctionBecomesGlobalAndUndoTurnsItBack(bool locals, bool callerFirst)
    {
        using var data = WithPlainScript("range", locals);
        var call = new EditCodeCommand("gml_Script_caller", "return range(5);");
        if (callerFirst) call.Apply(data);
        var before = State(data);
        var edit = new EditCodeCommand("gml_Script_range", Range);
        var group = new GroupCommand([edit]);
        Assert.NotNull(group.Touches);
        edit.Apply(data);
        Assert.Equal("gml_GlobalScript_range", edit.GlobalEntry);
        Assert.Null(group.Touches);
        Assert.Null(edit.Touches); // the project gets the renamed entry
        if (!callerFirst) call.Apply(data);
        Assert.Equal("gml_GlobalScript_range", data.Scripts.ByName("range")!.Code!.Name!.Content);
        Assert.Equal("gml_GlobalScript_range", data.Code.ByName("gml_Script_range")!.ParentEntry!.Name!.Content);
        Assert.Single(data.GlobalInitScripts, g => g.Code == data.Scripts.ByName("range")!.Code);
        Assert.Equal("gml_Script_range", Called(data, "gml_Script_caller"));
        Sound(data);
        if (!locals) // the older kind is only its lists here, not a file that can be written
            using (var again = GameMakerIO.Read(new MemoryStream(TestData.Bytes(data))))
                Assert.Contains("return arg0 * 2", CodeText.Decompile(again, "gml_GlobalScript_range"), StringComparison.Ordinal);
        if (!callerFirst) call.Revert(data);
        edit.Revert(data);
        Assert.Equal(before, State(data));
        edit.Apply(data);
        Assert.Equal("gml_Script_range", data.Scripts.ByName("gml_Script_range")!.Code!.Name!.Content);
    }

    [Fact]
    public void ATextThatDoesNotCompileLeavesThePlainScriptAsItWas()
    {
        using var data = WithPlainScript("range", locals: true);
        var before = State(data);
        Assert.ThrowsAny<InvalidOperationException>(() => new EditCodeCommand("gml_Script_range", Range + "\nvar = ;").Apply(data));
        Assert.ThrowsAny<InvalidOperationException>(() => new EditCodeCommand("gml_Script_range", Range + "\nenum E { A = 1, A = 2 }\nbreak;").Apply(data));
        Assert.Equal(before, State(data));
    }

    [Fact]
    public void TheMacrosOfAScriptThatBecomesGlobalGoWithItsNewName()
    {
        using var data = WithPlainScript("range", locals: false);
        new EditCodeCommand("gml_Script_range", "#macro OLD 1\nreturn OLD;").Apply(data);
        var edit = new EditCodeCommand("gml_Script_range", "#macro RATE 10\n" + Range);
        edit.Apply(data);
        Assert.Equal(["RATE"], MacroRegistry.Of(data).Table().Keys);
        Assert.Empty(MacroRegistry.Of(data).Table("gml_GlobalScript_range"));
        edit.Revert(data);
        Assert.Equal(["OLD"], MacroRegistry.Of(data).Table().Keys);
        edit.Apply(data);
        new EditCodeCommand("gml_GlobalScript_range", Range).Apply(data);
        Assert.Empty(MacroRegistry.Of(data).Table());
    }

    [Fact]
    public void APlainScriptOfHelpersBecomesGlobalOnlyWhenNothingCallsTheScriptItself()
    {
        const string helpers = "function helper(a) { return a; }";
        using var data = WithPlainScript("tools", locals: false);
        var edit = new EditCodeCommand("gml_Script_tools", helpers);
        edit.Apply(data);
        Assert.Equal("gml_GlobalScript_tools", edit.GlobalEntry);
        edit.Revert(data);
        new EditCodeCommand("gml_Script_caller", "return tools();").Apply(data);
        edit.Apply(data);
        Assert.Null(edit.GlobalEntry);
        Assert.Equal("gml_Script_tools", data.Scripts.ByName("tools")!.Code!.Name!.Content);
    }

    [Fact]
    public void ACallWrittenBeforeTheFunctionExistedReachesItAndUndoTakesItBack()
    {
        using var data = WithPlainScript("tools", locals: false);
        // A local variable of the name in other code has nothing to do with the call.
        new CodeEntryCommand("gml_Script_local").Apply(data);
        new EditCodeCommand("gml_Script_local", "var helper = argument0;\nreturn helper;").Apply(data);
        new CodeEntryCommand("gml_Script_own").Apply(data);
        new EditCodeCommand("gml_Script_own", "var helper = argument0;\nreturn helper(5);").Apply(data);
        const string early = "#macro FIVE 5\nif (FIVE > 4) { return helper(FIVE); }\nreturn 0;";
        new EditCodeCommand("gml_Script_caller", early).Apply(data);
        string[] Calls() => [.. data.Code.ByName("gml_Script_caller")!.Instructions.Select(i => i.ToString())];
        var before = Calls();
        Assert.Contains(before, i => i.Contains("helper", StringComparison.Ordinal) && i.StartsWith("push", StringComparison.Ordinal));
        var edit = new EditCodeCommand("gml_Script_tools", "function helper(a) { return a; }");
        edit.Apply(data);
        Assert.Contains(Calls(), i => i.Contains("gml_Script_helper(argc=1)", StringComparison.Ordinal));
        Assert.DoesNotContain(data.Code.ByName("gml_Script_own")!.Instructions, i => i.ToString().Contains("gml_Script_helper", StringComparison.Ordinal));
        Assert.Equal("5", MacroRegistry.Of(data).Table()["FIVE"].Trim());
        Assert.Null(edit.ChangedOwners);
        Sound(data);
        edit.Revert(data);
        Assert.Null(edit.Touches); // the undo changes the caller too
        Assert.Equal(before, Calls());
        Assert.Equal("5", MacroRegistry.Of(data).Table()["FIVE"].Trim());

        // A name some code gives a value to is a variable: the game set it on purpose.
        new CodeEntryCommand("gml_Script_other").Apply(data);
        new EditCodeCommand("gml_Script_other", "helper = argument0;").Apply(data);
        edit.Apply(data);
        Assert.Equal(before, Calls());
    }

    // What 1.2.2 saved: the function inside the plain script. The rename keeps the command from seeing a script.
    private static void DeclareInside(GameMakerData data)
    {
        data.Scripts.ByName("range").Name = data.Strings.MakeString("other");
        var group = new G3MLib.DataFile.Compiler.CodeImportGroup(data);
        group.QueueReplace(data.Code.ByName("gml_Script_range"), Range + "\nfunction helper(a) { return a; }");
        group.Import();
        data.Scripts.ByName("other").Name = data.Strings.MakeString("range");
    }

    [Fact]
    public async Task TheTabOfAScriptThatRepairMakesGlobalFollowsIt()
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir);
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                await window.OpenAsync(path);
                var workspace = window.Workspaces.Current!;
                workspace.History.Execute(ResourceTemplates.New(workspace.Data, "scripts", "range"));
                DeclareInside(workspace.Data);
                window.Docking.OpenTab("code", ResourceTypes.KeyOf("code", "gml_Script_range"), false);
                string? Shown()
                {
                    Dispatcher.UIThread.RunJobs();
                    return window.GetVisualDescendants().OfType<CodeEditorTab>().Single().Entry;
                }

                Assert.Equal("gml_Script_range", Shown());
                workspace.History.Execute(new RepairDataCommand());
                Assert.Equal("gml_GlobalScript_range", Shown());
                workspace.History.Undo();
                Assert.Equal("gml_Script_range", Shown());
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void RepairMakesTheScriptsOfAFileSavedWithThemGlobalAndUndoTurnsThemBack()
    {
        using var data = WithPlainScript("range", locals: true);
        new EditCodeCommand("gml_Script_caller", "return range(helper(5));").Apply(data);
        DeclareInside(data);
        MacroRegistry.Of(data).Set("gml_Script_range", new Dictionary<string, string> { ["RATE"] = "10" });
        var before = State(data);
        var repair = new RepairDataCommand();
        repair.Apply(data);
        Assert.Equal("gml_GlobalScript_range", data.Scripts.ByName("range")!.Code!.Name!.Content);
        Assert.Equal("gml_Script_range", Called(data, "gml_Script_caller"));
        Assert.Contains(repair.Repairs, r => r.Contains("1 scripts", StringComparison.Ordinal));
        Assert.Contains("RATE", MacroRegistry.Of(data).Table().Keys);
        Sound(data);
        repair.Revert(data);
        Assert.Equal(before, State(data));
        Assert.Equal("range", Called(data, "gml_Script_caller"));
    }

    [Fact]
    public async Task TheTabOfAScriptThatBecomesGlobalFollowsItAndSoDoesTheRecoveryAfterACrash()
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir);
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                await window.OpenAsync(path);
                var history = window.Workspaces.Current!.History;
                history.Execute(ResourceTemplates.New(window.Workspaces.Current.Data, "scripts", "range"));
                window.Docking.OpenTab("code", ResourceTypes.KeyOf("code", "gml_Script_range"), false);
                async Task<CodeEditorTab> Shown()
                {
                    Dispatcher.UIThread.RunJobs();
                    var tab = window.GetVisualDescendants().OfType<CodeEditorTab>().Single();
                    await tab.Ready;
                    return tab;
                }

                var tab = await Shown();
                tab.Editor.Text = Range;
                Assert.True(tab.Apply());
                tab = await Shown();
                Assert.Equal("gml_GlobalScript_range", tab.Entry);
                Assert.Equal(Range, tab.Text);
                Assert.False(tab.HasPending);

                // Typed text stays when the step is undone and done again under it.
                tab.Editor.Text = Range + "\n// more";
                history.Undo();
                Assert.Equal(("gml_Script_range", Range + "\n// more"), ((await Shown()).Entry, tab.Text));
                history.Redo();
                Assert.Same(tab, await Shown());
                Assert.Equal("gml_GlobalScript_range", tab.Entry);

                // The next edit goes to the global script, also when the journal is replayed.
                tab.Editor.Text = Range.Replace("* 2", "* 3", StringComparison.Ordinal);
                Assert.True(tab.Apply());
                window.Workspaces.Close();
                await window.OpenAsync(path);
                var again = window.Workspaces.Current!;
                Assert.Equal(3, again.RecoveredEdits);
                Assert.Contains("arg0 * 3", CodeText.Decompile(again.Data, "gml_GlobalScript_range"), StringComparison.Ordinal);

                again.History.Undo();
                window.Docking.OpenTab("code", ResourceTypes.KeyOf("code", "gml_GlobalScript_range"), false);
                again.History.Undo();
                Assert.Equal("gml_Script_range", (await Shown()).Entry);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void APlainScriptThatIsAFunctionBodyKeepsItsInnerFunctions()
    {
        using var data = TestData.Create();
        ResourceTemplates.New(data, "scripts", "range").Apply(data);
        new EditCodeCommand("gml_Script_range", "function twice(a) { return a * 2; }\nreturn twice(argument0);").Apply(data);
        Assert.Single(data.Code.ByName("gml_Script_range")!.ChildEntries);
    }

    [Fact]
    public void AGameFromBefore23GetsAFunctionBodyThatDoesNotRunAtTheStart()
    {
        using var data = TestData.Create();
        data.GeneralInfo.Major = 2;
        data.GeneralInfo.Minor = 2;
        var starts = data.GlobalInitScripts.Count;
        ResourceTemplates.New(data, "scripts", "range", global: true).Apply(data);
        Assert.Equal("gml_Script_range", data.Scripts.ByName("range")!.Code!.Name!.Content);
        Assert.Equal(starts, data.GlobalInitScripts.Count);
    }

    [Theory]
    [InlineData(Range, true)]
    [InlineData("// function range() {}\nreturn argument0 * 2;", false)]
    [InlineData("var f = function(a) { return a; };\nreturn f(argument0);", false)]
    public void AnImportedScriptIsGlobalOnlyWhenItDeclaresAFunction(string text, bool global)
    {
        using var data = TestData.Create();
        Assert.Equal(global, ScriptCalls.DeclaredFunctions(data, text).Count > 0);
    }

    // A global script "tools" with the function of its name, a helper it calls and a string that holds both names.
    private static GameMakerData WithTools()
    {
        var data = TestData.Create();
        ResourceTemplates.New(data, "scripts", "tools", global: true).Apply(data);
        new EditCodeCommand("gml_GlobalScript_tools", "function tools(a)\n{\n    return helper(a) + string_length(\"tools( helper(\");\n}\n\nfunction helper(a)\n{\n    return a * 2;\n}").Apply(data);
        return data;
    }

    private static string[] State(GameMakerData data) => [.. data.Code.Select(c => "code " + c.Name.Content), .. data.Scripts.Select(s => "script " + s.Name.Content), .. data.Functions.Select(f => "function " + f.Name.Content), .. data.GlobalInitScripts.Select(g => "start " + g.Code.Name.Content), .. data.CodeLocals?.Select(l => "locals " + l.Name.Content) ?? []];

    private static void Sound(GameMakerData data) => Assert.Empty(G3MLib.Modding.Integrity.DataIntegrityService.ValidateOnly(data).Issues);

    [Fact]
    public void AFunctionTakenOutOfAScriptLeavesTheFunctionListWithItsLastCall()
    {
        using var data = WithTools();
        ResourceTemplates.New(data, "scripts", "caller", global: true).Apply(data);
        new EditCodeCommand("gml_GlobalScript_caller", "function caller() { return helper(1); }").Apply(data);
        new EditCodeCommand("gml_GlobalScript_tools", "function tools(a) { return a; }").Apply(data);
        Assert.NotNull(data.Functions.ByName("gml_Script_helper")); // the caller still names it
        new EditCodeCommand("gml_GlobalScript_caller", "function caller() { return tools(1); }").Apply(data);
        Assert.Null(data.Functions.ByName("gml_Script_helper")); // the game would stop at its start
        Sound(data);
        using var again = WithTools();
        var cut = new EditCodeCommand("gml_GlobalScript_tools", "function tools(a) { return a; }");
        var full = State(again);
        cut.Apply(again);
        Assert.Null(again.Functions.ByName("gml_Script_helper"));
        cut.Revert(again);
        Assert.Equal(full, State(again));
    }

    [Fact]
    public void DeletingAGlobalScriptTakesItsFunctionsAlongAndUndoBringsThemBack()
    {
        using var data = WithTools();
        var before = State(data);
        var delete = new ResourceListCommand("scripts", ResourceListCommand.Delete, "tools");
        delete.Apply(data);
        Assert.DoesNotContain(State(data), n => n.Contains("tools", StringComparison.Ordinal) || n.Contains("helper", StringComparison.Ordinal));
        Sound(data);
        delete.Revert(data);
        Assert.Equal(before, State(data));
        Sound(data);

        // Many games list the functions before the script that declares them.
        foreach (var function in data.Scripts.Where(s => s.Code?.ParentEntry is not null).ToList())
        {
            data.Scripts.Remove(function);
            data.Scripts.Insert(0, function);
        }

        before = State(data);
        delete.Apply(data);
        delete.Revert(data);
        Assert.Equal(before, State(data));
    }

    [Fact]
    public void AGlobalScriptWhoseFunctionIsCalledIsDeletedOnlyByForceAndAFunctionOfItNeverAlone()
    {
        using var data = WithTools();
        ResourceTemplates.New(data, "scripts", "caller", global: true).Apply(data);
        new EditCodeCommand("gml_GlobalScript_caller", "function caller() { return helper(1); }").Apply(data);
        var before = State(data);
        Assert.Throws<CodeUseException>(() => new ResourceListCommand("scripts", ResourceListCommand.Delete, "tools").Apply(data));
        Assert.Throws<InvalidOperationException>(() => new ResourceListCommand("scripts", ResourceListCommand.Delete, "gml_Script_helper").Apply(data));
        Assert.Equal(before, State(data));
        new ResourceListCommand("scripts", ResourceListCommand.Delete, "tools", force: true).Apply(data);
        Assert.Null(data.Scripts.ByName("gml_Script_helper"));
        using var again = WithTools();
        Assert.Equal([("scripts", "tools"), ("objects", "gml_Script_helper")], BulkResources.WithoutInner(again, [("scripts", "tools"), ("scripts", "gml_Script_helper"), ("objects", "gml_Script_helper")]));
    }

    // The game stops at its start with "Unable to find function" for every entry of the function list that nothing defines.
    [Theory]
    [InlineData(true)] // the call goes first, then the script
    [InlineData(false)] // the script is deleted by force, then the call goes
    public void ADeletedScriptLeavesNoEntryInTheFunctionListOnceNothingCallsIt(bool callGoesFirst)
    {
        using var data = TestData.Create();
        ResourceTemplates.New(data, "scripts", "range", global: false).Apply(data);
        new EditCodeCommand("gml_Script_range", "return argument0 * 2;").Apply(data);
        ResourceTemplates.New(data, "scripts", "caller", global: true).Apply(data);
        new EditCodeCommand("gml_GlobalScript_caller", "global.a = range(5);").Apply(data);
        var delete = new ResourceListCommand("scripts", ResourceListCommand.Delete, "range", force: true);
        var edit = new EditCodeCommand("gml_GlobalScript_caller", "global.a = 5;");
        EditCommand[] steps = callGoesFirst ? [edit, delete] : [delete, edit];
        var before = Listed();
        Assert.Contains("range", before);
        steps[0].Apply(data);
        Assert.Contains("range", Listed()); // the script, or the call of it, still needs the entry
        steps[1].Apply(data);
        Assert.DoesNotContain("range", Listed());
        steps[1].Revert(data);
        steps[0].Revert(data);
        Assert.Equal(before, Listed());

        string[] Listed() => [.. data.Functions.Select(f => f.Name.Content ?? "")];
    }

    [Fact]
    public void RepairTakesFunctionsOutOfTheListThatNothingDefinesOrCalls()
    {
        using var data = WithTools();
        ResourceTemplates.New(data, "scripts", "caller", global: true).Apply(data);
        new EditCodeCommand("gml_GlobalScript_caller", "global.a = helper(1);").Apply(data);
        var before = data.Functions.Select(f => f.Name.Content).ToList();
        data.Functions.EnsureDefined("range", data.Strings); // left behind by an older version
        data.Functions.EnsureDefined("show_debug_message", data.Strings); // the runner has it
        var repair = new RepairDataCommand();
        repair.Apply(data);
        Assert.Contains(repair.Repairs, r => r.Contains("removed 1 functions", StringComparison.Ordinal));
        Assert.Equal([.. before, "show_debug_message"], data.Functions.Select(f => f.Name.Content));
        repair.Revert(data);
        Assert.Contains(data.Functions, f => f.Name.Content == "range");
    }

    // Without a script entry the game stops at its start, and a copy that calls the functions of the source changes with it.
    [Theory]
    [InlineData("objects", "obj_a", "gml_Object_obj_a_Create_0", "gml_Object_obj_b_Create_0", "obj_b")]
    [InlineData("scripts", "scr_a", "gml_Script_scr_a", "gml_Script_scr_b", "scr_b")]
    public void ADuplicateOwnsTheFunctionsInsideItsCode(string type, string source, string entry, string copiedEntry, string copy)
    {
        using var data = TestData.Create();
        ResourceTemplates.New(data, type, source, global: false).Apply(data);
        if (type == "objects") new ObjectEventCommand(source, ObjectEventCommand.Add, 0, 0).Apply(data);
        new EditCodeCommand(entry, "twice = function(a) { return a * 2; };\nglobal.a = twice(4);").Apply(data);
        data.Functions.EnsureDefined("other_" + source, data.Strings); // only looks like a part of the source
        var before = State();
        var duplicate = ResourceDuplicate.Build(type, source, copy);
        duplicate.Apply(data);

        var code = data.Code.ByName(copiedEntry);
        var inner = Assert.Single(code.ChildEntries);
        Assert.Single(data.Scripts, s => s.Code == inner && s.Name.Content == inner.Name.Content);
        Assert.Contains(code.Instructions, i => i.ValueFunction?.Name.Content == inner.Name.Content);
        Assert.DoesNotContain(code.Instructions, i => i.ValueFunction is { } f && data.Code.ByName(entry).ChildEntries.Any(c => c.Name.Content == f.Name.Content));
        Assert.DoesNotContain(data.Functions, f => f.Name.Content == "other_" + copy);
        duplicate.Revert(data);
        Assert.Equal(before, State());

        string[] State() => [.. data.Functions.Select(f => f.Name.Content ?? ""), .. data.Scripts.Select(x => x.Name.Content ?? ""), .. data.Code.Select(c => c.Name.Content ?? "")];
    }

    [Fact]
    public void ADuplicateKeepsUsingAFunctionOfAnotherCodeOfTheSameShape()
    {
        using var data = TestData.Create();
        ResourceTemplates.New(data, "scripts", "zed", global: true).Apply(data);
        new EditCodeCommand("gml_GlobalScript_zed", "function zed(a) { return a; }").Apply(data);
        ResourceTemplates.New(data, "scripts", "tools", global: true).Apply(data);
        new EditCodeCommand("gml_GlobalScript_tools", "global.f = zed;\nfunction helper(a) { return a * 2; }").Apply(data);
        ResourceTemplates.New(data, "objects", "obj_a", global: false).Apply(data);
        new ObjectEventCommand("obj_a", ObjectEventCommand.Add, 0, 0).Apply(data);
        new EditCodeCommand("gml_Object_obj_a_Create_0", "global.f = helper;\nfunction twice(a) { return a * 2; }").Apply(data);
        Assert.Equal(data.Code.ByName("gml_GlobalScript_tools").Instructions.Count, data.Code.ByName("gml_Object_obj_a_Create_0").Instructions.Count);

        ResourceDuplicate.Build("objects", "obj_a", "obj_b").Apply(data);
        var copy = data.Code.ByName("gml_Object_obj_b_Create_0");
        string?[] used = [.. copy.Instructions.Where(i => i.ValueFunction is not null).Select(i => i.ValueFunction.Name.Content)];
        Assert.Contains("gml_Script_helper", used);
        Assert.Contains(Assert.Single(copy.ChildEntries).Name.Content, used);
        Assert.DoesNotContain(data.Code.ByName("gml_Object_obj_a_Create_0").ChildEntries[0].Name.Content, used);
    }

    [Theory]
    [InlineData("tools", "caller")]
    [InlineData("caller", "tools")]
    public void ScriptsThatCallEachOtherAreDeletedTogetherAndTheJournalReplaysIt(string first, string second)
    {
        using var data = WithTools();
        ResourceTemplates.New(data, "scripts", "caller", global: true).Apply(data);
        new EditCodeCommand("gml_GlobalScript_caller", "function caller() { return helper(1); }").Apply(data);
        new EditCodeCommand("gml_GlobalScript_tools", "function tools(a) { return caller() + helper(a); }\nfunction helper(a) { return a; }").Apply(data);
        var before = State(data);
        var delete = BulkResources.Delete([("scripts", first, false), ("scripts", second, false)]);
        delete.Apply(data);
        Assert.DoesNotContain(State(data), n => n.Contains("tools", StringComparison.Ordinal) || n.Contains("helper", StringComparison.Ordinal) || n.Contains("caller", StringComparison.Ordinal));
        Sound(data);
        delete.Revert(data);
        Assert.Equal(before, State(data));
        EditCommand.Create(delete.Kind, new Dictionary<string, string>(delete.Args)).Apply(data);
        Sound(data);
    }

    [Fact]
    public void AFunctionThatAnotherScriptDeclaresIsRefusedInTheEditorAndTheImport()
    {
        using var dir = new TempDir();
        using var data = WithTools();
        ResourceTemplates.New(data, "scripts", "second", global: true).Apply(data);
        const string Text = "function helper(a) { return a; }";
        Assert.Contains("gml_GlobalScript_tools", Assert.Throws<InvalidOperationException>(() => ScriptCalls.CheckFunctionsFree(data, "gml_GlobalScript_second", Text)).Message, StringComparison.Ordinal);
        ScriptCalls.CheckFunctionsFree(data, "gml_GlobalScript_tools", Text); // its own function
        ScriptCalls.CheckFunctionsFree(data, "gml_GlobalScript_second", "function second() { }\nfunction fresh() { }");

        File.WriteAllText(dir.File("one.gml"), "function same() { return 1; }");
        File.WriteAllText(dir.File("two.gml"), "function same() { return 2; }");
        File.WriteAllText(dir.File("three.gml"), Text);
        void Import(params string[] files) => ResourceImport.Build(data, ResourceImport.Scan(data, [.. files.Select(dir.File)]).Items.Select(i => (i, ImportAction.Add)), ImportParts.All);
        Import("one.gml");
        Assert.Contains("gml_GlobalScript_one", Assert.Throws<InvalidDataException>(() => Import("one.gml", "two.gml")).Message, StringComparison.Ordinal);
        Assert.Contains("gml_GlobalScript_tools", Assert.Throws<InvalidDataException>(() => Import("three.gml")).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("function range(a) { return a * 2; }", true)]
    [InlineData("/* return */ function twice(a) { if (a) { return a * 2; } } // return 1\nglobal.x = \"return\";", true)]
    [InlineData("function twice(a) { return a * 2; }\nreturn twice(argument0);", false)]
    [InlineData("return argument0 * 2;", false)]
    [InlineData("function twice(a) { LOG return a; }", true)]
    public void AScriptFileIsGlobalUnlessItIsAFunctionBody(string text, bool global)
    {
        using var data = WithTools();
        new EditCodeCommand("gml_GlobalScript_tools", "#macro LOG show_debug_message(\"x\")\nfunction tools() { LOG }").Apply(data);
        Assert.Equal(global, ScriptCalls.IsGlobalText(data, "range", text));
    }

    [Fact]
    public void ACopyNamedLikeAFunctionOfAnotherScriptIsRefused()
    {
        using var data = WithTools();
        ResourceTemplates.New(data, "scripts", "second", global: true).Apply(data);
        Assert.Throws<InvalidOperationException>(() => ResourceDuplicate.Build("scripts", "second", "helper").Apply(data));
    }

    [Fact]
    public void ANewGlobalScriptUnderATakenNameLeavesTheCodeOfTheOldOneAlone()
    {
        using var data = WithTools();
        var before = CodeText.Decompile(data, "gml_GlobalScript_tools");
        ResourceTemplates.New(data, "scripts", "tools", force: true, global: true).Apply(data);
        Assert.Equal(before, CodeText.Decompile(data, "gml_GlobalScript_tools"));
    }

    [Fact]
    public void ACopyRenamesFunctionsPassedAsValuesAndInTemplateStringsAndTakesFreeNames()
    {
        using var data = WithTools();
        ResourceTemplates.New(data, "scripts", "taken", global: true).Apply(data);
        new EditCodeCommand("gml_GlobalScript_taken", "function helper_b() { return 1; }").Apply(data);
        new EditCodeCommand("gml_GlobalScript_tools", "function tools(a) { var f = helper; show_debug_message($\"helper {helper(a)}\"); return { helper: a, other: helper }; }\nfunction helper(a) { return a * 2; }").Apply(data);
        ResourceDuplicate.Build("scripts", "tools", "b").Apply(data);
        var code = data.Code.ByName("gml_GlobalScript_b")!;
        var called = code.Instructions.Select(i => i.ValueFunction?.Name?.Content).OfType<string>().ToList();
        Assert.Contains("gml_Script_helper_b2", called);
        Assert.DoesNotContain("gml_Script_helper", called);
        Assert.DoesNotContain("gml_Script_helper_b", called);
        var text = CodeText.Decompile(data, "gml_GlobalScript_b");
        Assert.Contains("helper {", text, StringComparison.Ordinal);
        Assert.Contains("helper: ", text, StringComparison.Ordinal);
        Assert.Contains("other: helper_b2", text, StringComparison.Ordinal);
        Sound(data);
    }

    [Fact]
    public void ACopyOfAGlobalScriptDeclaresFunctionsOfItsOwn()
    {
        using var data = WithTools();
        var before = State(data);
        var copy = ResourceDuplicate.Build("scripts", "tools", "tools2");
        copy.Apply(data);
        var text = CodeText.Decompile(data, "gml_GlobalScript_tools2");
        Assert.Contains("function tools2(", text, StringComparison.Ordinal);
        Assert.Contains("function helper_tools2(", text, StringComparison.Ordinal);
        Assert.Contains("return helper_tools2(", text, StringComparison.Ordinal);
        Assert.Contains("\"tools( helper(\"", text, StringComparison.Ordinal);
        Assert.Contains(data.GlobalInitScripts, g => g.Code.Name.Content == "gml_GlobalScript_tools2");
        Assert.All(data.Functions.Select(f => f.Name.Content!).Where(n => n.StartsWith("gml_Script_", StringComparison.Ordinal)), n => Assert.NotNull(data.Code.ByName(n)));
        Sound(data);
        copy.Revert(data);
        Assert.Equal(before, State(data));
    }

    [Fact]
    public void TheFunctionsOfAGlobalScriptAreNotListedAsUnreferencedAssets()
    {
        using var data = WithTools();
        var listed = UsageSearch.UnreferencedAssets(data, ReferenceCache.Of(data).Get(data, TestContext.Current.CancellationToken), cancellationToken: TestContext.Current.CancellationToken).Select(a => ResourceTypes.NameOf(a.Item)).ToList();
        Assert.DoesNotContain(listed, n => n!.StartsWith("gml_Script_", StringComparison.Ordinal));
    }
}
