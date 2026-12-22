using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

/// <summary>
/// Rule R5 for the main window: with the window squeezed, every control of an open tab, a dock panel and a settings section either lies inside the area that
/// clips it or has a scroll viewer that can bring it into view. Walks the first entry of each resource type of each fixture.
/// </summary>
public sealed class TabLayoutTests
{
    private static readonly Type[] Targets = [typeof(Button), typeof(TextBox), typeof(ComboBox), typeof(NumericUpDown), typeof(CheckBox), typeof(RadioButton), typeof(ToggleButton), typeof(Slider)];

    private static readonly string[] Types = ["general", "sprites", "tileSets", "sounds", "paths", "scripts", "shaders", "fonts", "timelines", "objects", "rooms", "extensions", "sequences", "animationCurves", "particleSystems", "texturePageItems", "embeddedTextures", "uiLayers"];

    [Theory]
    [InlineData(1100, 700)]
    [InlineData(800, 520)]
    [InlineData(1140, 510)] // a phone in landscape at the automatic scale
    [InlineData(360, 800)]
    [InlineData(460, 900)] // a phone in portrait
    public async Task EveryTabAndPanelIsReachableInASmallWindow(int width, int height)
    {
        using var dir = new TempDir();
        var problems = new List<string>();
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                if (width == 360) window.Workspaces.Settings.Update(x => x with { Density = Core.Settings.UiSizing.Touch, UiScale = 100 });
                (window.MinWidth, window.MinHeight) = (0, 0); // as on a phone, where the shell has no minimum
                window.Width = width;
                window.Height = height;
                foreach (var file in Corpus.Files(Corpus.Fixtures))
                {
                    await window.OpenAsync(file);
                    window.Docking.FitPortrait(width < height, again: true); // the phone app does this as the screen turns
                    var data = window.Workspaces.Current!.Data;
                    var tag = $"{Path.GetFileName(Path.GetDirectoryName(file))} {width}x{height}";
                    foreach (var type in Types)
                    {
                        if (ResourceTypes.All.First(t => t.Key == type).Items(data)?.FirstOrDefault() is not { } item) continue;
                        window.Docking.OpenTab("resource", ResourceTypes.KeyOf(type, ResourceTypes.NameOf(item)), false);
                        await Settle();
                        problems.AddRange(Audit(window).Select(p => $"{tag} {type}: {p}"));
                    }

                    foreach (var panel in (string[])["history", "git", "problems", "output", "usages", "reference", "search", "inspector"])
                    {
                        window.Registry.Execute("view.panel." + panel);
                        await Settle();
                        // The audit skips folded docks, so the panel asked for must not sit in one.
                        if (window.Docking.Find<Dock.Model.Core.IDockable>(panel)?.Owner is Dock.Model.Controls.IToolDock { Proportion: <= G3MStudio.Docking.StudioDock.FoldedShare }) problems.Add($"{tag} panel {panel}: its dock stayed folded");
                        problems.AddRange(Audit(window).Select(p => $"{tag} panel {panel}: {p}"));
                    }
                }
            }
            finally { window.Close(); }
        });
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems.Distinct()));
    }

    [Theory]
    [InlineData(800, 520)]
    [InlineData(360, 800)]
    [InlineData(460, 900)] // a phone in portrait: the categories sit in a row above the settings
    public async Task EverySettingsSectionIsReachableInASmallWindow(double width, double height)
    {
        using var dir = new TempDir();
        var problems = new List<string>();
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                if (width == 360) window.Workspaces.Settings.Update(x => x with { Density = Core.Settings.UiSizing.Touch, UiScale = 100 });
                (window.MinWidth, window.MinHeight) = (0, 0); // as on a phone, where the shell has no minimum
                window.Width = width;
                window.Height = height;
                window.Registry.Execute("settings.open");
                await Settle();
                var nav = window.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == "SettingsNav");
                Assert.Equal(width < Settings.SettingsPage.NarrowWidth ? Avalonia.Controls.Dock.Top : Avalonia.Controls.Dock.Left, DockPanel.GetDock(nav));
                for (var i = 0; i < nav.ItemCount; i++)
                {
                    nav.SelectedIndex = i;
                    await Settle();
                    problems.AddRange(Audit(window).Select(p => $"settings section {i}: {p}"));
                }
            }
            finally { window.Close(); }
        });
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems.Distinct()));
    }

    private static async Task Settle()
    {
        for (var i = 0; i < 4; i++)
        {
            await Task.Delay(40);
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Fact]
    public async Task FontActionsWrapOnAPhoneAndExportNeedsATexture()
    {
        using var dir = new TempDir();
        await HeadlessApp.Run(() =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                window.Workspaces.Settings.Update(x => x with { Density = Core.Settings.UiSizing.Touch, UiScale = 100 });
                var workspace = ThumbnailTests.Generate();
                var font = workspace.Data.Fonts[0];
                var texture = font.Texture;
                foreach (var sheet in new[] { texture, null })
                {
                    font.Texture = sheet!; // A missing texture is possible in a loaded file.
                    var view = new Editor.FontGlyphsView(font, workspace) { ExportRequested = (_, _) => { } };
                    window.Content = new ScrollViewer { Content = view, Width = 320, Height = 640 };
                    window.UpdateLayout();
                    var row = view.Children.OfType<WrapPanel>().Single(p => p.Children.Any(c => c.Name == "FontExportTtf"));
                    Assert.All(row.Children, c =>
                    {
                        Assert.True(c.Bounds.Width > 0 && c.Bounds.Right <= row.Bounds.Width + 1);
                        if (c.Name is "FontExportTtf" or "FontExportFnt") Assert.Equal(sheet is not null, c.IsEnabled);
                    });
                }
            }
            finally { window.Close(); }
        });
    }

    private static Rect Where(Control control, Visual root) => control.TransformToVisual(root) is { } matrix ? new Rect(default, control.Bounds.Size).TransformToAABB(matrix) : default;

    /// <summary>Controls that are shown, cut by the window or an ancestor that clips, and that no scroll viewer between them and that ancestor can scroll to.</summary>
    private static IEnumerable<string> Audit(Window window)
    {
        var client = new Rect(default, window.Bounds.Size).Inflate(1);
        foreach (var visual in window.GetVisualDescendants().OfType<Control>())
        {
            if (!Targets.Any(t => t.IsInstanceOfType(visual)) || !visual.IsEffectivelyVisible || visual.Bounds.Width < 1 || visual.Bounds.Height < 1) continue;
            // A folded dock hides its chrome on purpose; it comes back with the dock.
            if (visual.GetVisualAncestors().Any(a => a is StyledElement { DataContext: Dock.Model.Controls.IToolDock { Proportion: <= G3MStudio.Docking.StudioDock.FoldedShare } })) continue;
            // The editors behind a drawer (a side panel opened on a phone in portrait) are covered on purpose; they come back as it closes.
            if (visual.GetVisualAncestors().Any(a => a is StyledElement { DataContext: Dock.Model.Core.IDock { Id: "Centre", Proportion: < 1 - Core.Settings.UiSizing.DrawerShare + 0.01 } })) continue;
            var rect = Where(visual, window);
            var inside = client;
            var scrollers = new List<ScrollViewer>();
            foreach (var ancestor in visual.GetVisualAncestors().OfType<Control>())
            {
                if (ancestor is ScrollViewer scroller) scrollers.Add(scroller);
                if (ancestor is ScrollViewer || ancestor.ClipToBounds && ancestor is not Window) inside = inside.Intersect(Where(ancestor, window).Inflate(1));
            }

            if (inside.Contains(rect) || scrollers.Any(s => CanScroll(s, rect, Where(s, window)))) continue;
            yield return $"{visual.GetType().Name} '{visual.Name}' at {rect} is outside {inside} and nothing scrolls to it [{string.Join("; ", scrollers.Select(x => $"{x.GetType().Name} {x.Name} ext {x.Extent} view {x.Viewport} v={x.VerticalScrollBarVisibility}"))}]";
        }
    }

    private static bool CanScroll(ScrollViewer scroller, Rect rect, Rect viewport)
    {
        var verticalCut = rect.Top < viewport.Top - 1 || rect.Bottom > viewport.Bottom + 1;
        var horizontalCut = rect.Left < viewport.Left - 1 || rect.Right > viewport.Right + 1;
        return (!verticalCut || scroller.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled && scroller.Extent.Height > scroller.Viewport.Height + 1)
            && (!horizontalCut || scroller.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled && scroller.Extent.Width > scroller.Viewport.Width + 1);
    }
}
