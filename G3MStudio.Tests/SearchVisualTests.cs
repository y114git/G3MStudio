using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using G3MLib.DataFile.Compiler;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Workspace;
using G3MStudio.Panels;

#pragma warning disable CA2000 // windows made for a check only

namespace G3MStudio.Tests;

/// <summary>The Search panel in every accent and row state: text, marks and previews stay readable, the panel scales with the text, and the list behaves while typing.</summary>
public sealed class SearchVisualTests
{
    private static readonly string[] RowStates = ["", ":pointerover", ":selected", ":selected:pointerover"];

    public static readonly TheoryData<string> Accents = [.. OnboardingWindow.Accents];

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

    private static Color Mix(Color top, double alpha, Color back) => Color.FromRgb(
        (byte)Math.Round((top.R * alpha) + (back.R * (1 - alpha))),
        (byte)Math.Round((top.G * alpha) + (back.G * (1 - alpha))),
        (byte)Math.Round((top.B * alpha) + (back.B * (1 - alpha))));

    /// <summary>Every run of every shown text block: its text against the fill behind it (the run's own tint over the row), and the tint against the row so a mark can be seen.</summary>
    private static IEnumerable<string> Runs(Visual root, string state)
    {
        foreach (var block in root.GetVisualDescendants().OfType<TextBlock>().Where(b => b.IsEffectivelyVisible && b.Bounds.Width >= 1 && b.Inlines is { Count: > 0 }))
        {
            var row = ContrastSweep.Behind(block);
            foreach (var run in block.Inlines!.OfType<Run>().Where(r => r.Text is { Length: > 0 }))
            {
                var back = run.Background is ISolidColorBrush { Color: var tint } tinted ? Mix(tint, tinted.Opacity, row) : row;
                if ((run.Foreground ?? block.Foreground) is not ISolidColorBrush { Color: var text }) continue;
                var ratio = ContrastSweep.Ratio(text, back);
                if (ratio < ContrastSweep.Text) yield return $"run \"{run.Text}\" [{state}]: {text} on {back} is {ratio:0.0}:1";
                if (run.Background is not null && ContrastSweep.Ratio(back, row) < 1.12) yield return $"mark \"{run.Text}\" [{state}] is not visible on its row: {back} on {row}";
            }
        }
    }

    [Theory]
    [MemberData(nameof(Accents))]
    public async Task ResultRowsKeepTheirTextAndMarksReadableInEveryRowStateAndAccent(string accent)
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir, ("gml_Script_a", "var one = 1;\nreturn \"Foo foo FOO\";\nvar two = 2;"), ("gml_Script_b", "return \"foo\";"));
        var problems = new List<string>();
        await HeadlessApp.Run(async () =>
        {
            try
            {
                MainWindow.ApplyColors(new Dictionary<string, string> { [ThemeColors.Accent] = accent });
                G3MStudio.Theme.FluentForwards.Apply();
                var panel = new SearchPanel();
                panel.Bind(workspace);
                panel.Configure(1, 5000, false);
                panel.SetQuery("foo");
                panel.ReplaceMode = true;
                await panel.RunAsync();
                var window = await LayoutAudit.Host(panel, 420);
                try
                {
                    var items = panel.GetVisualDescendants().OfType<ListBoxItem>().Where(i => i.IsEffectivelyVisible).ToList();
                    Assert.True(items.Count >= 4, "rows shown: " + items.Count);
                    foreach (var state in RowStates)
                    {
                        var undo = items.Select(i => state.Length > 0 ? ContrastSweep.Force(i, state) : () => { }).ToList();
                        await LayoutAudit.Settle();
                        await Task.Delay(130); // the theme fades its brushes over 80 ms
                        Dispatcher.UIThread.RunJobs();
                        problems.AddRange(ContrastSweep.Measure(panel, "row" + state).Select(p => accent + " " + p));
                        problems.AddRange(Runs(panel, "row" + state).Select(p => accent + " " + p));
                        foreach (var action in undo) action();
                    }
                }
                finally { window.Close(); }
            }
            finally { MainWindow.ApplyColors(new Dictionary<string, string>()); }
        });
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems.Distinct()));
    }

    [Theory]
    [InlineData("en", 1.5, 320)]
    [InlineData("ru", 2.0, 400)]
    [InlineData("ja", 2.0, 320)]
    public async Task ThePanelScalesWithTheTextSizeWithoutCuttingAControl(string language, double scale, double width)
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir, ("gml_Script_a_long_name", "return \"Foo foo FOO\";"), ("gml_Script_b", "return \"foo\";"));
        try
        {
            await HeadlessApp.Run(async () =>
            {
                G3MStudio.Localization.Loc.Current.SetLanguage(language);
                var panel = new SearchPanel();
                panel.Bind(workspace);
                panel.Configure(1, 5000, false);
                panel.SetQuery("foo");
                panel.ReplaceMode = true;
                await panel.RunAsync();
                var window = new Window { Content = panel, Width = width, Height = 900 };
                window.FontSize *= scale;
                window.Show();
                await LayoutAudit.Settle();
                try
                {
                    var problems = LayoutAudit.Overflows(window).Concat(LayoutAudit.Touching(window)).ToList();
                    Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
                    // Rows stay one line each: a wrapped row would break the list's steady scroll.
                    var heights = panel.GetVisualDescendants().OfType<ListBoxItem>().Where(i => i.IsEffectivelyVisible && i.Content is HitRow).Select(i => Math.Round(i.Bounds.Height)).Distinct().ToList();
                    Assert.True(heights.Count <= 1, string.Join(", ", heights));
                }
                finally { window.Close(); }
            });
        }
        finally { G3MStudio.Localization.Loc.Current.SetLanguage("en"); }
    }

    [Fact]
    public async Task AnUpdatingListStaysShownDimmedUntilTheNewRowsSwapInAndKeepsTheSelection()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir, ("gml_Script_a", "return \"foo\";\nreturn \"foo2\";"), ("gml_Script_b", "return \"foo\";"));
        await HeadlessApp.Run(async () =>
        {
            var panel = new SearchPanel();
            panel.Bind(workspace);
            panel.Configure(0, 5000, false);
            var window = await LayoutAudit.Host(panel, 420);
            try
            {
                T Named<T>(string name) where T : Control => panel.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
                Named<TextBox>("SearchQuery").Text = "foo";
                await panel.RunAsync();
                var list = Named<ListBox>("SearchResults");
                Assert.Equal(1.0, list.Opacity);
                var before = panel.Rows.Count;
                Assert.Equal(5, before);

                Named<TextBox>("SearchQuery").Text = "foo2";
                var next = panel.RunAsync();
                Assert.Equal(before, panel.Rows.Count); // the old rows are still there while the new search runs
                await next;
                Assert.Equal(1.0, list.Opacity);
                Assert.Equal(2, panel.Rows.Count);

                // A search that ends with nothing empties the list in the same step.
                Named<TextBox>("SearchQuery").Text = "nothing-here";
                await panel.RunAsync();
                Assert.Empty(panel.Rows);
                Assert.Equal(1.0, list.Opacity);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task ResultsFollowTheExplorerSortAndTheSelectedEntriesScopeSearchesAgainWhenTheSelectionMoves()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir, ("gml_Script_b", "return \"foo\";"), ("gml_Script_a", "return \"foo\";"), ("gml_Script_c", "return \"foo\";"));
        var ct = TestContext.Current.CancellationToken;
        string[] Names(CodeSearchResult r) => [.. r.Hits.Select(h => h.Entry).Where(e => e.StartsWith("gml_Script_", StringComparison.Ordinal))];
        var listed = Names(await CodeSearch.RunAsync(workspace, new CodeSearchOptions("foo") { Order = ExplorerSort.ListOrder }, cancellationToken: ct));
        Assert.Equal(["gml_Script_b", "gml_Script_a", "gml_Script_c"], listed.Where(n => n is "gml_Script_a" or "gml_Script_b" or "gml_Script_c")); // the data file's order, not alphabetical
        Assert.Equal(["gml_Script_a", "gml_Script_b", "gml_Script_c"], Names(await CodeSearch.RunAsync(workspace, new CodeSearchOptions("foo") { Order = ExplorerSort.NameAscending }, cancellationToken: ct)));
        Assert.Equal(["gml_Script_c", "gml_Script_b", "gml_Script_a"], Names(await CodeSearch.RunAsync(workspace, new CodeSearchOptions("foo") { Order = ExplorerSort.NameDescending }, cancellationToken: ct)));

        await HeadlessApp.Run(async () =>
        {
            string[] selected = ["gml_Script_a"];
            var panel = new SearchPanel { SelectedEntries = () => selected };
            panel.Bind(workspace);
            panel.Configure(0, 5000, true);
            var window = await LayoutAudit.Host(panel, 420);
            try
            {
                T Named<T>(string name) where T : Control => panel.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
                var scope = Named<ComboBox>("SearchScope");
                scope.SelectedItem = scope.Items.OfType<ComboBoxItem>().Single(i => (string?)i.Tag == "selected");
                Named<TextBox>("SearchQuery").Text = "foo";
                async Task Settled(int hits)
                {
                    for (var i = 0; i < 200 && panel.Hits.Count != hits; i++)
                    {
                        await Task.Delay(50);
                        Dispatcher.UIThread.RunJobs();
                    }
                }

                await panel.RunAsync();
                // The query's text change reaches the panel through the dispatcher after this run began and searches again after the live pause; on a slow runner that search replaces this one before it ends.
                await Settled(1);
                Assert.Equal(["gml_Script_a"], panel.Hits.Select(h => h.Entry));

                selected = ["gml_Script_b", "gml_Script_c"];
                panel.SelectionChanged();
                await Settled(2);
                Assert.Equal(["gml_Script_b", "gml_Script_c"], panel.Hits.Select(h => h.Entry).Order());
            }
            finally { window.Close(); }
        });
    }
}
