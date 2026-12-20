namespace G3MStudio.Tests;

/// <summary>The default dock layout keeps the editors tall: a smaller bottom dock, folded in a window shorter than 700 layout px (0 is the automatic scale).</summary>
public sealed class DockDefaultTests
{
    [Theory]
    [InlineData(100, 1920, 1080, false)]
    [InlineData(125, 1536, 864, true)]
    [InlineData(150, 1280, 720, true)]
    [InlineData(200, 960, 540, true)]
    [InlineData(0, 960, 540, true)]
    public async Task TheBottomDockStartsFoldedOnlyInAShortWindow(int uiScale, int width, int height, bool folded)
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir);
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                window.Width = width;
                window.Height = height;
                window.Workspaces.Settings.Update(x => x with { UiScale = uiScale });
                await window.OpenAsync(path);
                window.UpdateLayout();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                var bottom = window.Docking.Find<Dock.Model.Controls.IToolDock>("BottomDock");
                Assert.True(folded == window.Docking.IsFolded("bottom"),
                    $"height {window.Height}, bounds {window.Bounds.Height}, scale {window.Workspaces.Settings.Current.UiScale}, bottom share {bottom?.Proportion}");
                Assert.False(window.Docking.IsFolded("left"));
                if (!folded) Assert.True(bottom!.Proportion <= 0.2, "the bottom dock takes at most a fifth");
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(1140, true)]
    [InlineData(1280, false)]
    public async Task ANarrowTouchScreenStartsWithTheInspectorFolded(double layoutWidth, bool folded)
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir);
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                await window.OpenAsync(path);
                window.Docking.FoldRightForWidth(layoutWidth);
                Assert.Equal(folded, window.Docking.IsFolded("right"));
                Assert.False(window.Docking.IsFolded("left"));
                Assert.Equal(folded ? Core.Settings.UiSizing.NarrowExplorerShare : Core.Settings.UiSizing.ExplorerShare, window.Docking.Find<Dock.Model.Controls.IToolDock>("LeftDock")!.Proportion, 3);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task PortraitFoldsTheSidesOpensOneAsADrawerAndLandscapeGivesThemBack()
    {
        using var dir = new TempDir();
        var path = TestData.WriteSample(dir);
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                await window.OpenAsync(path);
                var docking = window.Docking;
                double Share(string id) => docking.Find<Dock.Model.Controls.IToolDock>(id)!.Proportion;
                var (left, right) = (Share("LeftDock"), Share("RightDock"));

                docking.FitPortrait(true);
                Assert.True(docking.IsFolded("left") && docking.IsFolded("right"));
                docking.ToggleDock("right");
                docking.ToggleDock("left");
                Assert.Equal(Core.Settings.UiSizing.DrawerShare, Share("LeftDock"), 3);
                Assert.True(docking.IsFolded("right")); // one drawer at a time

                // Saved now, the layout comes back as the landscape one.
                var saved = docking.Save();
                docking.FitPortrait(false);
                Assert.Equal(left, Share("LeftDock"), 3);
                Assert.Equal(right, Share("RightDock"), 3);

                // A tablet in portrait: the drawer keeps a phone's width.
                docking.FitPortrait(true, width: 800);
                docking.ToggleDock("left");
                Assert.Equal(Core.Settings.UiSizing.DrawerWidth / 800, Share("LeftDock"), 3);
                docking.FitPortrait(false);
                docking.ToggleDock("left");
                docking.Restore(saved);
                Assert.Equal(left, Share("LeftDock"), 3);
                Assert.DoesNotContain(Core.Settings.UiSizing.DrawerShare.ToString(System.Globalization.CultureInfo.InvariantCulture), saved, StringComparison.Ordinal);
                Assert.Equal(right, Share("RightDock"), 3);
            }
            finally { window.Close(); }
        });
    }
}
