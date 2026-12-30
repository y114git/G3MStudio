using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using G3MLib.DataFile.Compiler;
using G3MStudio.Core.Workspace;
using G3MStudio.Panels;

namespace G3MStudio.Tests;

/// <summary>The search model (grouping, context, match spans, replace previews, scopes) and the Search panel built on it.</summary>
public sealed class SearchResultsTests
{
    private static async Task<Workspace> Open(TempDir dir, params (string Name, string Code)[] entries)
    {
        using var data = TestData.Create(1);
        var group = new CodeImportGroup(data);
        foreach (var (name, code) in entries) group.QueueReplace(name, code);
        group.Import();
        var path = TestData.Write(dir.File("data.win"), data);
        var userData = new UserData(dir.File("user"));
        return await new WorkspaceService(userData, RecentFiles.Load(userData)).OpenAsync(path, null, TestContext.Current.CancellationToken);
    }

    private static readonly (string, string)[] Two =
    [
        ("gml_Script_a", "return \"Foo foo FOO\";"),
        ("gml_Script_b", "var p1 = 1;\nvar p2 = 2;\nvar p3 = \"needle\";\nvar p4 = 4;\nvar p5 = 5;"),
    ];

    [Fact]
    public async Task AHitKnowsItsColumnItsMatchesAndItsContext()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir, Two);
        var ct = TestContext.Current.CancellationToken;

        var plain = await CodeSearch.RunAsync(workspace, new CodeSearchOptions("foo"), cancellationToken: ct);
        var line = Assert.Single(plain.Hits); // three matches on one line are one row
        Assert.Equal(3, line.Matches!.Count);
        Assert.Equal("Foo", line.Text.Substring(line.Matches[0].Start, line.Matches[0].Length));
        Assert.True(line.Column >= line.Text.IndexOf("Foo", StringComparison.Ordinal) + 1); // the column counts the untrimmed line, so an indent only moves it right

        foreach (var context in new[] { 0, 1, 2 })
        {
            var hit = Assert.Single((await CodeSearch.RunAsync(workspace, new CodeSearchOptions("needle") { Context = context }, cancellationToken: ct)).Hits);
            Assert.Equal(context, hit.Before?.Count ?? 0);
            Assert.Equal(context, hit.After?.Count ?? 0);
        }

        var two = Assert.Single((await CodeSearch.RunAsync(workspace, new CodeSearchOptions("needle") { Context = 2 }, cancellationToken: ct)).Hits);
        Assert.Contains("2", two.Before![1], StringComparison.Ordinal); // the line right above the match comes last
        Assert.Contains("4", two.After![0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReplacePreviewsFollowPlainRegexAndPreserveCaseRules()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir, Two);
        var ct = TestContext.Current.CancellationToken;

        var plain = Assert.Single((await CodeSearch.RunAsync(workspace, new CodeSearchOptions("foo", Replacement: "bar"), cancellationToken: ct)).Hits);
        Assert.All(plain.Matches!, m => Assert.Equal("bar", m.Replacement));

        var kept = Assert.Single((await CodeSearch.RunAsync(workspace, new CodeSearchOptions("foo", Replacement: "bar") { PreserveCase = true }, cancellationToken: ct)).Hits);
        Assert.Equal(["Bar", "bar", "BAR"], kept.Matches!.Select(m => m.Replacement));
        Assert.Contains("Bar bar BAR", kept.Replaced, StringComparison.Ordinal);

        foreach (var template in new[] { "[$1]", @"[\1]" })
        {
            var group = Assert.Single((await CodeSearch.RunAsync(workspace, new CodeSearchOptions("(f)oo", UseRegex: true, Replacement: template), cancellationToken: ct)).Hits);
            Assert.All(group.Matches!, m => Assert.True(m.Replacement is "[F]" or "[f]", m.Replacement));
        }
    }

    [Fact]
    public async Task ScopeAndNamePatternsNarrowTheEntriesAndTheCapCutsTheList()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir, ("gml_Script_a", "return \"foo\";"), ("gml_Script_b", "return \"foo\";"), ("gml_Script_c", "return \"foo\";"));
        var ct = TestContext.Current.CancellationToken;
        async Task<string[]> Entries(CodeSearchOptions o) => [.. (await CodeSearch.RunAsync(workspace, o, cancellationToken: ct)).Hits.Select(h => h.Entry)];

        Assert.Equal(["gml_Script_a", "gml_Script_b", "gml_Script_c"], await Entries(new CodeSearchOptions("foo") { Scope = CodeScope.Scripts }));
        Assert.Empty(await Entries(new CodeSearchOptions("foo") { Scope = CodeScope.Objects }));
        Assert.Equal(["gml_Script_b"], await Entries(new CodeSearchOptions("foo") { Entries = ["gml_Script_b"] }));
        Assert.Equal(["gml_Script_a", "gml_Script_c"], await Entries(new CodeSearchOptions("foo") { Files = "!*_b" }));
        Assert.Equal(["gml_Script_c"], await Entries(new CodeSearchOptions("foo") { Files = "Script_c" })); // no wildcard: part of a name

        var cut = await CodeSearch.RunAsync(workspace, new CodeSearchOptions("foo") { MaxHits = 2 }, cancellationToken: ct);
        Assert.True(cut.Truncated);
        Assert.Equal(2, cut.Hits.Count);
        Assert.False((await CodeSearch.RunAsync(workspace, new CodeSearchOptions("foo") { MaxHits = 3 }, cancellationToken: ct)).Truncated);
    }

    [Fact]
    public void TheResultListGroupsFoldsAndKeepsChoicesAcrossSearches()
    {
        static CodeHit Hit(string entry, int line) => new(entry, line, "x", "y");
        var list = new SearchResultList();
        list.Add([Hit("b", 2), Hit("a", 9), Hit("a", 3)]);
        list.Sort();
        Assert.Equal(["a", "a", "b"], list.All.Select(h => h.Entry));
        Assert.Equal([3, 9], list.HitsOf("a").Select(h => h.Line));
        Assert.Equal(2, list.Entries);

        list.SetFolded("a", true);
        list.SetIncluded(Hit("b", 2), false);
        Assert.Equal(["GroupRow", "GroupRow", "HitRow"], list.Rows().Select(r => r.GetType().Name)); // a is folded: its matches are not rows
        Assert.Single(list.Chosen.Where(h => h.Entry == "a"), h => h.Line == 3);
        Assert.DoesNotContain(list.Chosen, h => h.Entry == "b");

        list.Clear(); // a new search: the fold and the left-out match stay
        list.Add([Hit("a", 3), Hit("b", 2)]);
        Assert.True(list.IsFolded("a"));
        Assert.False(list.IsIncluded(Hit("b", 2)));
        list.Truncated = true;
        Assert.IsType<MoreRow>(list.Rows().Last());

        list.Remove([Hit("b", 2)]);
        Assert.Equal(1, list.Entries); // an entry without matches goes
        Assert.Equal(1, list.Count);
    }

    [Fact]
    public void ALongLineIsCutBeforeItsFirstMatch()
    {
        var text = new string('a', 80) + "needle" + new string('b', 10);
        var hit = new CodeHit("e", 1, text, Matches: [new CodeMatch(80, 6)]);
        var (shown, matches) = SearchSnippet.Around(hit);
        Assert.StartsWith("…", shown, StringComparison.Ordinal);
        Assert.Equal("needle", shown.Substring(matches[0].Start, 6));
        Assert.True(shown.Length < text.Length);
        Assert.Same(hit.Text, SearchSnippet.Around(hit with { Matches = [new CodeMatch(3, 2)] }).Text); // a match near the start leaves the line alone
    }

    private static async Task WithPanel(Workspace workspace, Func<SearchPanel, Task> body)
    {
        await HeadlessApp.Run(async () =>
        {
            var panel = new SearchPanel();
            panel.Bind(workspace);
            panel.Configure(1, 5000, false);
            var window = new Window { Content = panel, Width = 500, Height = 600 };
            window.Show();
            try { await body(panel); }
            finally { window.Close(); }
        });
    }

    private static T Named<T>(SearchPanel panel, string name) where T : Control => panel.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    [Fact]
    public async Task ThePanelListsGroupsWithCountsAndAnInvalidPatternShowsAnErrorAtOnce()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir, Two);
        await WithPanel(workspace, async panel =>
        {
            Named<TextBox>(panel, "SearchQuery").Text = "needle";
            await panel.RunAsync();
            Assert.Equal(["GroupRow", "HitRow"], panel.Rows.Select(r => r.GetType().Name));
            Assert.Equal(1, ((GroupRow)panel.Rows[0]).Count);
            Assert.Equal("1 result in 1 entry", panel.Status);
            Assert.Equal(["needle"], [.. panel.Hits.Select(h => h.Text[h.Matches![0].Start..(h.Matches[0].Start + h.Matches[0].Length)])]);

            panel.ToggleFold("gml_Script_b");
            var item = Assert.Single(panel.Rows);
            Assert.True(((GroupRow)item).Collapsed);

            Named<CheckBox>(panel, "SearchRegex").IsChecked = true;
            Named<TextBox>(panel, "SearchQuery").Text = "(";
            await panel.RunAsync();
            Assert.NotEqual("", panel.Error);
            Assert.Empty(panel.Rows);
        });
    }

    [Fact]
    public async Task ANewerSearchWinsAndTheCapAddsAShowMoreRow()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir, ("gml_Script_a", "return \"foo\";"), ("gml_Script_b", "return \"foo\";"), ("gml_Script_c", "return \"foo\";"));
        await WithPanel(workspace, async panel =>
        {
            Named<TextBox>(panel, "SearchQuery").Text = "nothing-like-this";
            var stale = panel.RunAsync();
            Named<TextBox>(panel, "SearchQuery").Text = "foo";
            await Task.WhenAll(stale, panel.RunAsync());
            Assert.Equal(3, panel.Hits.Count);
            Assert.DoesNotContain("cancelled", panel.Status, StringComparison.OrdinalIgnoreCase);

            panel.Configure(1, 2, false);
            await panel.RunAsync();
            Assert.Equal(2, panel.Hits.Count);
            Assert.IsType<MoreRow>(panel.Rows[^1]);
        });
    }

    [Fact]
    public async Task ReplaceAllWritesTheCheckedMatchesAsOneUndoStepAndTheRestStaysListed()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir, ("gml_Script_a", "return \"foo\";"), ("gml_Script_b", "return \"foo\";"), ("gml_Script_c", "return \"foo\";"));
        await WithPanel(workspace, async panel =>
        {
            Named<TextBox>(panel, "SearchQuery").Text = "foo";
            panel.ReplaceMode = true;
            Named<TextBox>(panel, "SearchReplace").Text = "bar";
            await panel.RunAsync();
            Assert.Equal(3, panel.Chosen.Count);
            Assert.All(panel.Hits, h => Assert.Equal("bar", h.Matches![0].Replacement));

            panel.Uncheck(panel.Hits.Single(h => h.Entry == "gml_Script_b"));
            panel.AskReplaceAll();
            Assert.Equal("Replace 2 matches in 2 entries? One Undo takes them all back.", Named<TextBlock>(panel, "SearchConfirm").Text);
            await panel.ReplaceAllAsync();

            Assert.Equal(["gml_Script_b"], panel.Hits.Select(h => h.Entry)); // only the left-out match remains
            foreach (var (entry, expected) in new[] { ("gml_Script_a", "bar"), ("gml_Script_b", "foo"), ("gml_Script_c", "bar") })
                Assert.Contains(expected, CodeText.Decompile(workspace.Data, entry), StringComparison.Ordinal);

            workspace.Undo(); // one step takes both entries back
            Assert.All(["gml_Script_a", "gml_Script_b", "gml_Script_c"], e => Assert.Contains("foo", CodeText.Decompile(workspace.Data, e), StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task UpAndDownTheResultsOpensTheNextMatchOnF4()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir, ("gml_Script_a", "return \"foo\";"), ("gml_Script_b", "return \"foo\";"));
        await WithPanel(workspace, async panel =>
        {
            var opened = new List<string>();
            panel.OpenRequested += hit => opened.Add(hit.Entry);
            Named<TextBox>(panel, "SearchQuery").Text = "foo";
            await panel.RunAsync();
            panel.Step(1);
            panel.Step(1);
            panel.Step(1); // past the last match nothing moves
            panel.Step(-1);
            Assert.Equal(["gml_Script_a", "gml_Script_b", "gml_Script_a"], opened);
            Dispatcher.UIThread.RunJobs();
        });
    }
}
