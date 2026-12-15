using G3MLib.DataFile.Compiler;
using Avalonia.Controls;
using G3MStudio.Core.Workspace;
using G3MStudio.Editor;

namespace G3MStudio.Tests;

public sealed class CodeNavigationTests
{
    private const string Defs = "#macro LIMIT 10\nenum Mode { off, on }\nglobal.score = 0;\nfunction helper(a)\n{\n    return a;\n}\n";

    // The sample file with a second code entry that declares a macro, an enum, a global and a function for the whole game.
    private static async Task WithTab(Func<CodeEditorTab, Workspace, Task> body, string entry = "gml_Script_probe", Action<Workspace>? setup = null)
    {
        using var dir = new TempDir();
        string path;
        using (var data = TestData.Create(3, withCode: true))
        {
            var group = new CodeImportGroup(data);
            group.QueueReplace("gml_GlobalScript_defs", "global.score = 0;");
            group.Import();
            path = TestData.Write(dir.File("data.win"), data);
        }

        var userData = new UserData(dir.File("user"));
        using var workspace = await new WorkspaceService(userData, RecentFiles.Load(userData)).OpenAsync(path, null, TestContext.Current.CancellationToken);
        workspace.Edit(new EditCodeCommand("gml_GlobalScript_defs", Defs)); // the applied text keeps its macros and enums, which compiled code inlines
        setup?.Invoke(workspace);
        await GmlProjectSymbols.ReadyAsync(workspace);
        await HeadlessApp.Run(async () =>
        {
            var tab = new CodeEditorTab(workspace, entry);
            var window = new Window { Content = tab, Width = 900, Height = 600 };
            window.Show();
            try
            {
                await tab.Ready;
                await body(tab, workspace);
            }
            finally { window.Close(); }
        });
    }

    private static readonly string[] Declared = ["LIMIT", "Mode", "score", "helper"];

    private static int At(CodeEditorTab tab, string part) => tab.Text.IndexOf(part, StringComparison.Ordinal) + 1;

    [Fact]
    public async Task EveryResourceKindLeadsToItsTab()
    {
        await WithTab((tab, workspace) =>
        {
            var named = new List<(string Type, string Name)>();
            using (workspace.Lock.Read())
                foreach (var type in ResourceTypes.All.Where(t => !t.IsData && t.Key is not ("general" or "code" or "scripts")))
                    if (type.Items(workspace.Data)?.Select(ResourceTypes.NameOf).FirstOrDefault(n => n.Length > 0 && (char.IsLetter(n[0]) || n[0] == '_') && n.All(c => char.IsLetterOrDigit(c) || c == '_')) is { } name)
                        named.Add((type.Key, name));
            Assert.Contains(named, n => n.Type == "objects");
            tab.Editor.Text = string.Join("\n", named.Select(n => $"x = {n.Name};")) + "\n";
            foreach (var (type, name) in named)
            {
                var target = tab.TargetAt(At(tab, " " + name + ";") + 1);
                Assert.True(target is { Kind: NavKind.Resource } && target.Value.Key == ResourceTypes.KeyOf(type, name), $"{type}:{name} led to {target}");
            }

            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task DeclarationsInThisTextMoveTheCaret()
    {
        await WithTab((tab, _) =>
        {
            tab.Editor.Text = "#macro SIZE 4\nenum Dir { up, down }\nfunction step() { }\nspeed_now = 2;\nstep();\nvar a = SIZE + Dir.down + speed_now;\n";
            var use = tab.Text.LastIndexOf("step", StringComparison.Ordinal) + 1;
            Assert.Equal(new NavTarget(NavKind.Local, "", "step", tab.Text.IndexOf("function step", StringComparison.Ordinal)), tab.TargetAt(use));
            Assert.Equal(NavKind.Local, tab.TargetAt(tab.Text.LastIndexOf("SIZE", StringComparison.Ordinal) + 1)?.Kind);
            Assert.Equal(tab.Text.IndexOf("down", StringComparison.Ordinal), tab.TargetAt(tab.Text.LastIndexOf("down", StringComparison.Ordinal) + 1)?.Offset);
            Assert.Equal(tab.Text.IndexOf("speed_now", StringComparison.Ordinal), tab.TargetAt(tab.Text.LastIndexOf("speed_now", StringComparison.Ordinal) + 1)?.Offset);

            tab.GoToDefinition(use);
            Assert.Equal(tab.Text.IndexOf("function step", StringComparison.Ordinal), tab.Editor.CaretOffset);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task DeclarationsInAnotherEntryOpenThatEntryAndBuiltInsOpenTheReference()
    {
        await WithTab((tab, _) =>
        {
            tab.Editor.Text = "var n = LIMIT + Mode.on + global.score + helper(1);\ndraw_text(0, 0, n);\n";
            var defs = ResourceTypes.KeyOf("code", "gml_GlobalScript_defs");
            foreach (var name in Declared)
            {
                var target = tab.TargetAt(At(tab, name));
                Assert.True(target is { Kind: NavKind.Code } && target.Value.Key == defs, $"{name} led to {target}");
            }

            (string, string)? definition = null;
            string? help = null;
            tab.DefinitionRequested += (key, name) => definition = (key, name);
            tab.HelpRequested += word => help = word;
            tab.GoToDefinition(At(tab, "LIMIT"));
            Assert.Equal((defs, "LIMIT"), definition);
            Assert.Equal(NavKind.Builtin, tab.TargetAt(At(tab, "draw_text"))?.Kind);
            tab.GoToDefinition(At(tab, "draw_text"));
            Assert.Equal("draw_text", help);
            return Task.CompletedTask;
        });
    }

    // obj_0 with a Create event that sets hp and a Step event that changes it.
    private const string Create = "gml_Object_obj_0_Create_0", Step = "gml_Object_obj_0_Step_0";

    private static void AddEvents(Workspace workspace)
    {
        workspace.Edit(new ObjectEventCommand("obj_0", ObjectEventCommand.Add, 0, 0));
        workspace.Edit(new ObjectEventCommand("obj_0", ObjectEventCommand.Add, 3, 0));
        workspace.Edit(new EditCodeCommand(Create, "hp = 3;"));
        workspace.Edit(new EditCodeCommand(Step, "hp = hp - 1;"));
    }

    [Fact]
    public async Task TheCreateEntryOfAnInstanceVariableIsReadOncePerEditStep()
    {
        await WithTab((_, workspace) =>
        {
            Assert.Equal(Create, GmlNames.VariableEntry(workspace, "obj_0", "hp"));
            // Code changed outside the history is not read again until the next edit step, so the underline can ask on every pointer move.
            using (workspace.Lock.Write())
            {
                var group = new CodeImportGroup(workspace.Data);
                group.QueueReplace(Create, "mp = 3;");
                group.Import();
            }

            Assert.Equal(Create, GmlNames.VariableEntry(workspace, "obj_0", "hp"));
            workspace.Edit(new EditCodeCommand(Create, "mp = 3;"));
            Assert.Null(GmlNames.VariableEntry(workspace, "obj_0", "hp"));
            return Task.CompletedTask;
        }, setup: AddEvents);
    }

    [Fact]
    public async Task AnAssignedNameLeadsToItsDeclarationBeforeItsAssignmentHere()
    {
        await WithTab((tab, _) =>
        {
            tab.Editor.Text = "hp = hp - 1;\nx = 4;\nscore = 1;\nglobal.score += 1;\nlives = 2;\n";
            // hp is set by the Create code, x is built in, global.score is the global of the other entry, lives is set only here.
            Assert.Equal(new NavTarget(NavKind.Code, ResourceTypes.KeyOf("code", Create), "hp"), tab.TargetAt(1));
            Assert.Equal(NavKind.Builtin, tab.TargetAt(tab.Text.IndexOf("x =", StringComparison.Ordinal))?.Kind);
            Assert.Equal(new NavTarget(NavKind.Code, ResourceTypes.KeyOf("code", "gml_GlobalScript_defs"), "score"), tab.TargetAt(At(tab, ".score") + 1));
            Assert.Equal(new NavTarget(NavKind.Local, "", "lives", tab.Text.IndexOf("lives", StringComparison.Ordinal)), tab.TargetAt(At(tab, "lives")));
            Assert.Null(tab.DeclarationOffset("hp"));
            Assert.Null(tab.DeclarationOffset("x"));
            return Task.CompletedTask;
        }, Step, AddEvents);
    }

    [Fact]
    public async Task AMethodDeclaredInTheCreateCodeLeadsThereLikeAnAssignedOne()
    {
        await WithTab((tab, workspace) =>
        {
            workspace.Edit(new EditCodeCommand(Create, "hp = 3;\nfunction foo() {\n}\n"));
            tab.Editor.Text = "foo();\nobj_0.foo();\n";
            var create = new NavTarget(NavKind.Code, ResourceTypes.KeyOf("code", Create), "foo");
            Assert.Equal(create, tab.TargetAt(At(tab, "foo")));
            Assert.Equal(create, tab.TargetAt(At(tab, ".foo") + 1));
            return Task.CompletedTask;
        }, Step, AddEvents);
    }

    [Fact]
    public async Task ABareNameDoesNotLeadToAGlobalAssignedElsewhere()
    {
        await WithTab((tab, _) =>
        {
            tab.Editor.Text = "score += 1;\n";
            Assert.Null(tab.TargetAt(At(tab, "score")));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ALocalLeadsToItsDeclarationInItsOwnFunction()
    {
        await WithTab((tab, _) =>
        {
            tab.Editor.Text = "function a() { var count = 1; return count; }\nfunction b(count) { return count; }\nfunction c() { return count; }\n";
            var second = tab.Text.IndexOf("count", tab.Text.IndexOf("function b", StringComparison.Ordinal), StringComparison.Ordinal);
            Assert.Equal(tab.Text.IndexOf("count", StringComparison.Ordinal), tab.TargetAt(tab.Text.IndexOf("return count", StringComparison.Ordinal) + 8)?.Offset);
            Assert.Equal(second, tab.TargetAt(tab.Text.IndexOf("return count", second, StringComparison.Ordinal) + 8)?.Offset);
            // c has no local of that name: the locals of a and b are not its declaration.
            Assert.Null(tab.TargetAt(tab.Text.LastIndexOf("count", StringComparison.Ordinal) + 1));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task TheTextAreaGetsItsOwnCursorBackWhenTheUnderlineGoes()
    {
        await WithTab((tab, _) =>
        {
            EditorOptions.SetNavigation(Core.Settings.CodeNavigation.CtrlClick, false, true);
            tab.Editor.Text = "helper(1);\n";
            tab.UpdateLayout();
            var area = tab.Editor.TextArea;
            var before = area.Cursor;
            // A point of the editor over "helper".
            var point = Enumerable.Range(0, 400).Select(x => new Avalonia.Point(x, 8)).First(p => tab.Editor.GetPositionFromPoint(p) is { IsAtEndOfLine: false } position && tab.Editor.Document.GetOffset(position.Location) == 2);
            tab.ShowLinkAt(Avalonia.Input.KeyModifiers.Control, point);
            Assert.NotNull(tab.LinkSpan);
            Assert.True(area.IsSet(Avalonia.Input.InputElement.CursorProperty));
            tab.ShowLinkAt(Avalonia.Input.KeyModifiers.None, null);
            Assert.Null(tab.LinkSpan);
            Assert.False(area.IsSet(Avalonia.Input.InputElement.CursorProperty));
            Assert.Same(before, area.Cursor);
            return Task.CompletedTask;
        });
    }
}
