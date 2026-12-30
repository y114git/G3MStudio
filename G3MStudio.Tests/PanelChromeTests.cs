using Avalonia;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;
using G3MStudio.Localization;

namespace G3MStudio.Tests;

/// <summary>Panel titles and the tab strips of the docks are never cut: at every interface scale and language the title shows whole, and no tab is drawn half.</summary>
public sealed class PanelChromeTests
{
    internal static async Task Settle(Window? window = null)
    {
        for (var i = 0; i < 5; i++)
        {
            await Task.Delay(30);
            Dispatcher.UIThread.RunJobs();
            window?.UpdateLayout();
        }
    }

    internal static async Task<MainWindow> Shown(TempDir dir, string path, string language, int uiScale, int width, int height)
    {
        var window = TabsWorkspaceTests.NewWindow(dir);
        await window.OpenAsync(path);
        window.Width = width;
        window.Height = height;
        window.Show();
        Loc.Current.SetLanguage(language);
        window.Workspaces.Settings.Update(x => x with { UiScale = uiScale });
        await Settle(window);
        return window;
    }

    private static readonly string[] Languages = ["en", "ru", "es", "ja", "zh_cn"];
    private static readonly (int Scale, int Width, int Height)[] Sizes = [(100, 1920, 1080), (125, 1536, 864), (150, 1280, 720), (200, 960, 540), (200, 800, 450)];

    private static readonly string[] Panels = ["history", "search", "inspector"];

    public static TheoryData<string, int, int, int> Screens()
    {
        var data = new TheoryData<string, int, int, int>();
        foreach (var language in Languages)
            foreach (var (scale, width, height) in Sizes) data.Add(language, scale, width, height);
        return data;
    }

    [Theory]
    [MemberData(nameof(Screens))]
    public async Task EveryPanelTitleShowsWhole(string language, int uiScale, int width, int height)
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir);
        await HeadlessApp.Run(async () =>
        {
            var window = await Shown(dir, path, language, uiScale, width, height);
            try
            {
                foreach (var panel in Panels) window.Registry.Execute("view.panel." + panel);
                await Settle(window);
                var cut = new List<string>();
                foreach (var title in window.DockHost.GetVisualDescendants().OfType<ToolChromeControl>().Select(c => c.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "PART_Title")))
                {
                    if (!title.IsEffectivelyVisible || string.IsNullOrEmpty(title.Text)) continue;
                    var wanted = new FormattedText(title.Text, CultureInfo.CurrentCulture, title.FlowDirection, new Typeface(title.FontFamily, title.FontStyle, title.FontWeight), title.FontSize, null).Width;
                    if (title.Bounds.Width + 0.5 < wanted) cut.Add($"'{title.Text}' gets {title.Bounds.Width:0} of {wanted:0}");
                }

                Assert.True(cut.Count == 0, $"{language} {uiScale}% {width}x{height}: {string.Join("; ", cut)}");
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task AHeaderOrStripThatLoadedIsNotWiredAgain()
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir, objects: 2);
        await HeadlessApp.Run(async () =>
        {
            var window = await Shown(dir, path, "en", 100, 1280, 720);
            try
            {
                window.Registry.Execute("view.panel.history");
                window.Docking.OpenTab("resource", "objects:obj_0", false);
                await Settle(window);
                var host = window.DockHost;
                // the dock wired its headers and strips when they first loaded; a second Loaded must find them wired
                var chromes = host.GetVisualDescendants().OfType<ToolChromeControl>().ToList();
                var strips = host.GetVisualDescendants().OfType<TemplatedControl>().Where(c => c is DocumentTabStrip or ToolTabStrip).ToList();
                Assert.NotEmpty(chromes);
                Assert.NotEmpty(strips);
                foreach (var chrome in chromes) Assert.False(G3MStudio.Docking.ToolHeaderFit.Watch(chrome));
                foreach (var strip in strips) Assert.False(G3MStudio.Docking.TabStripFit.Watch(strip));
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("es", 200, 960, 540)]
    [InlineData("ru", 200, 800, 450)]
    [InlineData("ru", 150, 1280, 720)]
    public async Task ATabCutByTheStripEdgeShowsNoCloseButtonAndTheChosenTabIsWhole(string language, int uiScale, int width, int height)
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir, objects: 12);
        await HeadlessApp.Run(async () =>
        {
            var window = await Shown(dir, path, language, uiScale, width, height);
            try
            {
                window.Registry.Execute("view.panel.search");
                for (var n = 0; n < 11; n++) window.Docking.OpenTab("resource", "objects:obj_" + n, false);
                await Settle(window);
                var problems = new List<string>();
                var strips = window.DockHost.GetVisualDescendants().OfType<Control>().Where(c => c is DocumentTabStrip or ToolTabStrip).ToList();
                Assert.NotEmpty(strips);
                foreach (var strip in strips)
                {
                    var view = strip.GetVisualDescendants().OfType<ScrollViewer>().First().Presenter!;
                    foreach (var item in strip.GetVisualDescendants().OfType<ContentControl>().Where(c => c is DocumentTabStripItem or ToolTabStripItem))
                    {
                        var left = item.TranslatePoint(default, view)!.Value.X;
                        var whole = left >= -0.5 && left + item.Bounds.Width <= view.Bounds.Width + 0.5;
                        var close = item.GetVisualDescendants().OfType<Button>().FirstOrDefault();
                        if (!whole && close is { Opacity: > 0 }) problems.Add($"{strip.GetType().Name} tab at {left:0} width {item.Bounds.Width:0} of {view.Bounds.Width:0} keeps its close button");
                        if (!whole && item.Classes.Contains(":selected")) problems.Add($"{strip.GetType().Name} chosen tab at {left:0} width {item.Bounds.Width:0} of {view.Bounds.Width:0} is cut");
                    }
                }

                Assert.True(problems.Count == 0, $"{language} {uiScale}%: {string.Join("; ", problems)}");
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task TheChosenTabStaysWholeWhenItsTitleGrows()
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir, objects: 12);
        await HeadlessApp.Run(async () =>
        {
            var window = await Shown(dir, path, "en", 100, 800, 450);
            try
            {
                for (var n = 0; n < 11; n++) window.Docking.OpenTab("resource", "objects:obj_" + n, false);
                await Settle(window);
                var strip = window.DockHost.GetVisualDescendants().OfType<DocumentTabStrip>().First();
                var view = strip.GetVisualDescendants().OfType<ScrollViewer>().First().Presenter!;
                var chosen = strip.GetVisualDescendants().OfType<DocumentTabStripItem>().Single(t => t.IsSelected);
                var before = chosen.Bounds.Width;
                ((Dock.Model.Core.IDockable)chosen.DataContext!).Title += " with more text";
                await Settle(window);
                Assert.True(chosen.Bounds.Width > before, "the tab must grow");
                Assert.True(chosen.TranslatePoint(new Point(chosen.Bounds.Width, 0), view)!.Value.X <= view.Bounds.Width + 0.5, "the chosen tab is cut");
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task TheWheelScrollsTheTabsAlsoWithThePointerBetweenTwoTabs()
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir, objects: 12);
        await HeadlessApp.Run(async () =>
        {
            var window = await Shown(dir, path, "en", 100, 800, 450);
            try
            {
                for (var n = 0; n < 11; n++) window.Docking.OpenTab("resource", "objects:obj_" + n, false);
                await Settle(window);
                var strip = window.DockHost.GetVisualDescendants().OfType<DocumentTabStrip>().First();
                var scroll = strip.GetVisualDescendants().OfType<ScrollViewer>().First();
                var tabs = strip.GetVisualDescendants().OfType<DocumentTabStripItem>().OrderBy(t => t.TranslatePoint(default, window)!.Value.X).ToList();
                Assert.True(scroll.Extent.Width > scroll.Viewport.Width, "the tabs must overflow the strip");
                var view = scroll.Presenter!;
                tabs = [.. tabs.Where(t => t.TranslatePoint(default, view)!.Value.X >= 0 && t.TranslatePoint(new Point(t.Bounds.Width, 0), view)!.Value.X <= view.Bounds.Width)];
                Assert.True(tabs.Count >= 2, "two whole tabs must show");
                var first = tabs[0];
                var at = first.TranslatePoint(new Point(first.Bounds.Width, first.Bounds.Height / 2), window)!.Value;
                // The point just past the first tab, before the next one starts.
                var gap = new Point(at.X + 0.5, at.Y);
                Assert.Null((Avalonia.Input.InputExtensions.InputHitTest(window, gap) as Visual)?.FindAncestorOfType<DocumentTabStripItem>(true));
                var before = scroll.Offset.X;
                Assert.True(before > 0, "the strip must have room to scroll back");
                Avalonia.Headless.HeadlessWindowExtensions.MouseWheel(window, gap, new Vector(0, 1));
                await Settle(window);
                Assert.NotEqual(before, scroll.Offset.X);
            }
            finally { window.Close(); }
        });
    }
}
