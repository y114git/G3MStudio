using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using G3MLib.DataFile.Compiler;
using G3MStudio.Core.Workspace;
using G3MStudio.Panels;

namespace G3MStudio.Tests;

/// <summary>Edge cases of the Search feature: empty matches, line endings, very long lines, timeouts, scopes, re-entrant replace.</summary>
public sealed class SearchHardeningTests
{
    private static List<CodeHit> Scan(string text, CodeSearchOptions options) =>
        CodeSearch.Scan("e", text, options, CodeSearch.CreateRegex(options), CodeSearch.CreateMatcher(options)) ?? [];

    [Theory]
    [InlineData("^")]
    [InlineData("$")]
    [InlineData(@"\b")]
    public void AnEmptyMatchIsNoHitInASearchButAReplaceCanInsertThere(string pattern)
    {
        var search = new CodeSearchOptions(pattern, UseRegex: true);
        Assert.Empty(Scan("abc\n\nxyz", search));

        var replace = Scan("abc\nxyz", new CodeSearchOptions(pattern, UseRegex: true, Replacement: ">"));
        Assert.Equal(2, replace.Count);
        Assert.All(replace, h => Assert.All(h.Matches!, m => Assert.Equal(0, m.Length)));
    }

    [Fact]
    public void AMatchInsideTheTrimmedIndentKeepsAnEmptyMarkInsteadOfANegativeOne()
    {
        var hit = Assert.Single(Scan("        x = 1;", new CodeSearchOptions("  ")));
        Assert.All(hit.Matches!, m => Assert.True(m.Length >= 0 && m.Start + m.Length <= hit.Text.Length));
    }

    [Fact]
    public void AStarPatternListsOnlyLinesWhereItMatchesSomething()
    {
        var hits = Scan("baab\nxyz", new CodeSearchOptions("a*", UseRegex: true));
        var hit = Assert.Single(hits);
        Assert.Equal(1, hit.Line);
        Assert.Equal("aa", hit.Text.Substring(hit.Matches![0].Start, hit.Matches[0].Length));
    }

    [Fact]
    public void CrLfAndLfTextGiveTheSameHitsAndAnEndAnchorSeesTheLineEnd()
    {
        var options = new CodeSearchOptions(@"foo;$", UseRegex: true);
        var lf = Scan("a = foo;\nb = 1;", options);
        var crlf = Scan("a = foo;\r\nb = 1;\r\n", options);
        Assert.Equal(lf.Select(h => (h.Line, h.Text)), crlf.Select(h => (h.Line, h.Text)));
        Assert.Single(crlf);
        Assert.DoesNotContain('\r', crlf[0].Text);
    }

    [Fact]
    public void AWholeWordQueryThatStartsWithASymbolStillFindsItselfAfterAWord()
    {
        var hits = Scan("a.foo\n.foo\nafoo", new CodeSearchOptions(".foo", WholeWord: true));
        Assert.Equal([1, 2], hits.Select(h => h.Line));
        Assert.Empty(Scan("foobar", new CodeSearchOptions("foo", WholeWord: true)));
        Assert.Single(Scan("größe = 1", new CodeSearchOptions("größe", WholeWord: true)));
        Assert.Empty(Scan("größen = 1", new CodeSearchOptions("größe", WholeWord: true)));
    }

    [Fact]
    public void TheTurkishCapitalIMatchesLikeAnyOtherLetter()
    {
        var previous = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("tr-TR");
            Assert.Single(Scan("TITLE = 1", new CodeSearchOptions("title")));
            Assert.Single(Scan("TITLE = 1", new CodeSearchOptions("title", UseRegex: true)));
        }
        finally { Thread.CurrentThread.CurrentCulture = previous; }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void AVeryLongLineIsCutAroundTheMatchWithoutSplittingASurrogatePairAndTheOffsetsStayExact(int pad)
    {
        var line = new string('x', pad) + string.Concat(Enumerable.Repeat("\U0001F600", 25_000)) + "needle" + string.Concat(Enumerable.Repeat("\U0001F600", 25_000));
        var options = new CodeSearchOptions("needle") { Context = 1 };
        var hit = Assert.Single(Scan("var a;\n    " + line + "\nvar b;", options));

        Assert.True(hit.Text.Length <= 310, "length " + hit.Text.Length);
        Assert.Equal("needle", hit.Text.Substring(hit.Matches![0].Start, hit.Matches[0].Length));
        Assert.NotEqual(0, hit.LineHash);
        Assert.True(CodeSearch.SameLine(hit, "  " + line));
        Assert.False(CodeSearch.SameLine(hit, line + "!"));
        Assert.Equal(4 + pad + 50_000 + 1, hit.Column); // the column counts the untrimmed line: 4 spaces, the pad, then the emoji
        for (var i = 0; i < hit.Text.Length; i++)
        {
            if (char.IsHighSurrogate(hit.Text[i])) Assert.True(i + 1 < hit.Text.Length && char.IsLowSurrogate(hit.Text[i + 1]), "lone high surrogate");
            if (char.IsLowSurrogate(hit.Text[i])) Assert.True(i > 0 && char.IsHighSurrogate(hit.Text[i - 1]), "lone low surrogate");
        }
    }

    [Fact]
    public void ALongContextLineIsCutToo()
    {
        var hits = Scan(new string('c', 100_000) + "\nneedle\n" + new string('d', 100_000), new CodeSearchOptions("needle") { Context = 1 });
        var hit = Assert.Single(hits);
        Assert.True(hit.Before![0].Length <= 301);
        Assert.True(hit.After![0].Length <= 301);
    }

    [Fact]
    public void AnEmptyOrBlankPatternListIsNoRestriction()
    {
        Assert.True(SearchScopes.Filter(new CodeSearchOptions("x") { Files = " , ; ! " })("gml_Script_a"));
        var options = new CodeSearchOptions("x") { Files = "!*_Draw_* gml_Object_*" };
        var filter = SearchScopes.Filter(options);
        Assert.True(filter("gml_Object_obj_a_Step_0"));
        Assert.False(filter("gml_Object_obj_a_Draw_0"));
        Assert.False(filter("gml_Script_a"));
        Assert.True(SearchScopes.Filter(new CodeSearchOptions("x") { Files = "a(b)[1]+c" })("gml_Script_a(b)[1]+c")); // symbols are literal
        Assert.False(SearchScopes.Filter(new CodeSearchOptions("x") { Files = "gml_Script_a" })("gml_Script_b"));
    }

    [Fact]
    public void ACatastrophicPatternStopsWithATimeoutInsteadOfHanging()
    {
        var options = new CodeSearchOptions("(a+)+$", UseRegex: true);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Throws<RegexMatchTimeoutException>(() => Scan(new string('a', 60) + "!", options));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), clock.Elapsed.ToString());
    }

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

    [Fact]
    public async Task AResultExactlyAtTheCapIsNotTruncatedAndOneMoreIs()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir, ("gml_Script_a", "return \"foo\";"), ("gml_Script_b", "return \"foo\";"), ("gml_Script_c", "return \"foo\";"));
        var ct = TestContext.Current.CancellationToken;
        var exact = await CodeSearch.RunAsync(workspace, new CodeSearchOptions("foo") { MaxHits = 3 }, cancellationToken: ct);
        Assert.Equal(3, exact.Hits.Count);
        Assert.False(exact.Truncated);
        var cut = await CodeSearch.RunAsync(workspace, new CodeSearchOptions("foo") { MaxHits = 2 }, cancellationToken: ct);
        Assert.Equal(2, cut.Hits.Count);
        Assert.True(cut.Truncated);
    }

    [Fact]
    public async Task ACappedListIsTheFirstMatchesInTheChosenOrderEveryTime()
    {
        using var dir = new TempDir();
        var scripts = Enumerable.Range(0, 40).Select(i => ($"gml_Script_s{i:00}", "return \"foo\"; return \"foo\";")).ToArray();
        using var workspace = await Open(dir, scripts);
        var ct = TestContext.Current.CancellationToken;
        for (var run = 0; run < 5; run++)
        {
            var cut = await CodeSearch.RunAsync(workspace, new CodeSearchOptions("foo") { MaxHits = 10, Order = ExplorerSort.NameAscending }, cancellationToken: ct);
            Assert.True(cut.Truncated);
            Assert.Equal(["gml_Script_s00", "gml_Script_s01", "gml_Script_s02", "gml_Script_s03", "gml_Script_s04"], [.. cut.Hits.Select(h => h.Entry).Distinct()]);
        }
    }

    [Fact]
    public void ARegexThatStartsInTheIndentOfALineStillFindsIt()
    {
        var hit = Assert.Single(Scan("    // note\nplain", new CodeSearchOptions(@"^\s*//", UseRegex: true)));
        Assert.Equal(1, hit.Line);
        Assert.Equal("// note", hit.Text);
        Assert.Equal(0, hit.Matches![0].Start);
        Assert.Equal(2, hit.Matches[0].Length);
        var trailing = Assert.Single(Scan("x = 1;   \ny", new CodeSearchOptions(@"\s+$", UseRegex: true)));
        Assert.Equal(1, trailing.Line);
    }

    [Fact]
    public async Task ReplaceAllTwiceInARowIsOneUndoStepAndEscapeClearsTheQuery()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir, ("gml_Script_a", "return \"Foo\";"), ("gml_Script_b", "return \"foo\";"));
        await HeadlessApp.Run(async () =>
        {
            var panel = new SearchPanel();
            panel.Bind(workspace);
            panel.Configure(0, 5000, false);
            var window = new Window { Content = panel, Width = 500, Height = 600 };
            window.Show();
            try
            {
                T Named<T>(string name) where T : Control => panel.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
                panel.ReplaceMode = true;
                Named<TextBox>("SearchQuery").Text = "foo";
                Named<TextBox>("SearchReplace").Text = "bar";
                await panel.RunAsync();
                Assert.Equal(2, panel.Chosen.Count);

                await Task.WhenAll(panel.ReplaceAllAsync(), panel.ReplaceAllAsync());
                Assert.Contains("bar", CodeText.Decompile(workspace.Data, "gml_Script_b"), StringComparison.Ordinal);
                workspace.Undo();
                Assert.Contains("foo", CodeText.Decompile(workspace.Data, "gml_Script_b"), StringComparison.Ordinal);

                var query = Named<TextBox>("SearchQuery");
                panel.FocusQuery();
                Dispatcher.UIThread.RunJobs();
                window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("", query.Text);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("en", 160, 700)]
    [InlineData("en", 240, 260)]
    [InlineData("ru", 160, 700)]
    [InlineData("ru", 320, 260)]
    [InlineData("ja", 160, 700)]
    [InlineData("ja", 480, 700)]
    public async Task APanelFullOfResultsKeepsEveryControlInViewAndTheRowsOneLine(string language, double width, double height)
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir, ("gml_Script_a_very_long_entry_name_that_does_not_fit_in_a_narrow_dock", "return \"Foo foo FOO\";\nvar s = \"" + new string('x', 5000) + " foo\";"), ("gml_Script_b", "return \"foo\";"));
        try
        {
            await HeadlessApp.Run(async () =>
            {
                G3MStudio.Localization.Loc.Current.SetLanguage(language);
                var panel = new SearchPanel();
                panel.Bind(workspace);
                panel.Configure(1, 5000, false);
                var window = await LayoutAudit.Host(panel, width, height);
                panel.ReplaceMode = true;
                T Named<T>(string name) where T : Control => panel.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
                Named<TextBox>("SearchQuery").Text = "foo";
                Named<TextBox>("SearchReplace").Text = "bar";
                await panel.RunAsync();
                await LayoutAudit.Settle();
                try
                {
                    // In a short window the options scroll, and a button inside the scrolled part lies behind the list in the layout rectangles: only the cut-off check applies there.
                    var problems = LayoutAudit.Overflows(window).Concat(height > 400 ? LayoutAudit.Touching(window) : []).ToList();
                    Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
                    Assert.DoesNotContain(panel.GetVisualDescendants().OfType<ScrollViewer>(), v => v.HorizontalScrollBarVisibility == Avalonia.Controls.Primitives.ScrollBarVisibility.Visible);
                }
                finally { window.Close(); }
            });
        }
        finally { G3MStudio.Localization.Loc.Current.SetLanguage("en"); }
    }

    [Fact]
    public async Task ReplaceInAnOpenEditorUsesItsUnsavedTextAndKeepsTheCaretAndTheEditorUndo()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir, ("gml_Script_a", "var a = 1;\nvar b = 2;\nvar c = 3;"));
        await HeadlessApp.Run(async () =>
        {
            var tab = new G3MStudio.Editor.CodeEditorTab(workspace, "gml_Script_a");
            var panel = new SearchPanel();
            panel.Bind(workspace);
            panel.Configure(0, 5000, false);
            panel.BeforeRun = () => tab.Apply(); // what the window does: typed text reaches the model before a search or replace
            var window = new Window { Content = new StackPanel { Children = { tab, panel } }, Width = 600, Height = 900 };
            window.Show();
            try
            {
                await tab.Ready;
                tab.Editor.Document.Insert(0, "var typed = 9;\n"); // a comment would not survive the decompiler
                tab.Editor.CaretOffset = tab.Editor.Text.Length;
                T Named<T>(string name) where T : Control => panel.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
                panel.ReplaceMode = true;
                Named<TextBox>("SearchQuery").Text = "= 2";
                Named<TextBox>("SearchReplace").Text = "= 20";
                await panel.RunAsync();
                await panel.ReplaceAllAsync();
                await tab.Ready;

                Assert.Contains("var typed = 9;", tab.Editor.Text, StringComparison.Ordinal);
                Assert.Contains("var b = 20;", tab.Editor.Text, StringComparison.Ordinal);
                Assert.Equal(tab.Editor.Text.Length, tab.Editor.CaretOffset);
                Assert.True(tab.Editor.Document.UndoStack.CanUndo);
                tab.Editor.Document.UndoStack.Undo(); // one step takes the replace back and leaves the typed line
                Assert.Contains("var b = 2;", tab.Editor.Text, StringComparison.Ordinal);
                Assert.Contains("var typed = 9;", tab.Editor.Text, StringComparison.Ordinal);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task RunningASearchLeavesTheExplorerFilterAndTheOpenTabsAlone()
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir, objects: 1, withCode: true);
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                await window.OpenAsync(path);
                window.Explorer.SetFilterText("obj");
                var rows = window.Explorer.Model.Rows.Count;
                var tab = window.Docking.ActiveTabId;
                window.Registry.Execute("edit.findInCode");
                Dispatcher.UIThread.RunJobs();
                var panel = window.GetVisualDescendants().OfType<SearchPanel>().Single();
                window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "SearchQuery").Text = "return";
                Dispatcher.UIThread.RunJobs(); // the posted TextChanged starts its pause before the run stops it
                await panel.RunAsync();
                Assert.NotEmpty(panel.Hits);
                Assert.Equal(rows, window.Explorer.Model.Rows.Count);
                Assert.Equal(tab, window.Docking.ActiveTabId);
                // Find Usages is its own panel and still answers while the search list is full.
                var usages = window.GetVisualDescendants().OfType<UsagesPanel>().SingleOrDefault();
                if (usages is not null)
                {
                    await usages.ShowAsync("x", Task.FromResult<IReadOnlyList<UsageHit>>([]));
                    Assert.NotEqual("", usages.Status);
                    Assert.NotEmpty(panel.Hits);
                }
            }
            finally { window.Close(); }
        });
    }
}
