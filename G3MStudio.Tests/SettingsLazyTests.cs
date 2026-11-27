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
}
