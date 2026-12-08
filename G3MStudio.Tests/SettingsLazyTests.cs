using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using G3MStudio.Settings;

namespace G3MStudio.Tests;

public sealed class SettingsLazyTests(ITestOutputHelper output)
{
    private const int PromptsSection = 14;

    private static bool Has(MainWindow window, string name)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return window.GetVisualDescendants().OfType<Control>().Any(c => c.Name == name);
    }

    [Fact]
    public async Task ACategoryBuildsWhenChosenOrSearchedAndTheFirstOpeningIsFaster()
    {
        using var dir = new TempDir();
        await HeadlessApp.Run(() =>
        {
            double Open(bool all, out MainWindow shown)
            {
                SettingsPage.BuildAllUpFront = all;
                var window = TabsWorkspaceTests.NewWindow(dir);
                var watch = Stopwatch.StartNew();
                window.Registry.Execute("settings.open");
                Dispatcher.UIThread.RunJobs();
                var ms = watch.Elapsed.TotalMilliseconds;
                shown = window;
                return ms;
            }

            try
            {
                Open(true, out var warm); // the first opening pays for the JIT of every builder
                warm.Close();
                var full = Open(true, out var eager);
                eager.Close();
                var lazy = Open(false, out var window);
                output.WriteLine($"settings page open: all categories {full:F0} ms, lazy {lazy:F0} ms");
                Assert.True(Has(window, "SettingsNav"));
                Assert.False(Has(window, "ResetPrompts")); // the prompts category is not built yet
                var saved = window.Workspaces.Settings.Current;
                var page = window.GetVisualDescendants().OfType<SettingsPage>().Single();
                page.ShowSection(PromptsSection);
                Assert.True(Has(window, "ResetPrompts"));
                Assert.Same(saved, window.Workspaces.Settings.Current); // filling the controls of a category is not a change of a setting
                Budget.AssertUnder(lazy, full * 0.7, "lazy opening against all categories", output);

                // A search looks in every category, so it builds them all.
                page.ShowSection(0);
                var search = window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "SettingsSearch");
                search.Text = "prompt";
                Assert.True(Has(window, "ResetPrompts"));
                window.Close();
            }
            finally { SettingsPage.BuildAllUpFront = true; }

            return Task.CompletedTask;
        });
    }

    // The shortcut list has hundreds of rows: the first show at once and the rest follow in batches, so the page opens fast.
    [Fact]
    public async Task TheShortcutListShowsItsFirstRowsAtOnceAndTheRestFollow()
    {
        using var dir = new TempDir();
        await HeadlessApp.Run(() =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                var editor = new ShortcutsEditor(window.Registry, window.Workspaces.Settings);
                int rows() => editor.GetVisualDescendants().Count(c => c is Avalonia.Controls.Border b && b.Classes.Contains("row"));
                var host = new Window { Content = editor, Width = 900, Height = 700 };
                host.Show();
                var first = rows();
                Assert.InRange(first, 1, 40);
                for (var i = 0; i < 50 && rows() < window.Registry.All.Count(); i++) Dispatcher.UIThread.RunJobs();
                Assert.Equal(window.Registry.All.Count(), rows());
                host.Close();
            }
            finally { window.Close(); }

            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ARebindOutOfTheFilterRemovesItsRow()
    {
        using var dir = new TempDir();
        await HeadlessApp.Run(() =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                var editor = new ShortcutsEditor(window.Registry, window.Workspaces.Settings);
                var host = new Window { Content = editor, Width = 900, Height = 700 };
                host.Show();
                var command = window.Registry.All.First(c => c.Shortcut is not null);
                bool Shown() => editor.GetVisualDescendants().OfType<Button>().Any(b => b.Name == "Shortcut_" + command.Id);
                editor.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "ShortcutFilter").Text = command.Shortcut;
                for (var i = 0; i < 50; i++) Dispatcher.UIThread.RunJobs();
                Assert.True(Shown());
                editor.Set(command.Id, 0, "Ctrl+Alt+Shift+F12");
                for (var i = 0; i < 50; i++) Dispatcher.UIThread.RunJobs();
                Assert.False(Shown());
                host.Close();
            }
            finally { window.Close(); }

            return Task.CompletedTask;
        });
    }
}
