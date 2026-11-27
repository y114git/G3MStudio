using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;
using Dock.Model.Avalonia.Controls;
using G3MStudio.Docking;
using G3MStudio.Panels;

namespace G3MStudio.Tests;

public sealed class OpenEditorsTests
{
    private static async Task Settle()
    {
        for (var i = 0; i < 25; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
    }

    // A closing tab fades out first, so wait for the list instead of a fixed time.
    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 300 && !done(); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
    }

    private static StudioDock NewDock() => new(panel: id => id == StudioDock.OpenEditorsId ? new TextBlock { Name = "OpenEditorsStub" } : null, editor: tab => new TextBlock { Text = tab.Key });

    [Fact]
    public Task ThePanelListsTheTabsActivatesOnAClickAndClosesFromTheRowButton() => HeadlessApp.Run(async () =>
    {
        var dock = NewDock();
        var control = new DockControl();
        dock.Attach(control);
        var panel = new OpenEditorsPanel(dock, _ => new ContextMenu(), _ => { });
        var window = new Window { Width = 1200, Height = 800, Content = new DockPanel { Children = { panel, control } } };
        DockPanel.SetDock(panel, Avalonia.Controls.Dock.Left);
        window.Show();
        try
        {
            dock.OpenTab("resource", "sprites:spr_a", false);
            dock.OpenTab("resource", "sprites:spr_b", false);
            await Settle();
            Assert.Equal(["spr_a", "spr_b"], panel.Titles);

            var list = panel.GetVisualDescendants().OfType<ListBox>().Single();
            list.SelectedIndex = 0;
            await Settle();
            Assert.Equal(dock.OpenTabs().First(t => t.Title == "spr_a").Tab.Id, dock.ActiveTabId);

            var close = list.ContainerFromIndex(0)!.GetVisualDescendants().OfType<Button>().Single(); // the row of spr_a
            close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => panel.Titles.Count == 1);
            Assert.Equal(["spr_b"], panel.Titles);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task AClosedPanelListensToNothing() => HeadlessApp.Run(async () =>
    {
        var dock = NewDock();
        var control = new DockControl();
        dock.Attach(control);
        var host = new ContentControl();
        var panel = new OpenEditorsPanel(dock, _ => new ContextMenu(), _ => { });
        host.Content = panel;
        var window = new Window { Width = 800, Height = 600, Content = new DockPanel { Children = { host, control } } };
        window.Show();
        try
        {
            dock.OpenTab("resource", "sprites:spr_a", false);
            await Settle();
            Assert.Single(panel.Titles);

            host.Content = null; // off screen: the panel is detached and stops listening
            await Settle();
            dock.OpenTab("resource", "sprites:spr_b", false);
            await Settle();
            Assert.Single(panel.Titles);

            host.Content = panel; // on screen again: it reads the tabs anew
            await Settle();
            Assert.Equal(2, panel.Titles.Count);
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task TabStripsAreHiddenOnlyWhileThePanelIsOpen() => HeadlessApp.Run(async () =>
    {
        var dock = NewDock();
        dock.TabIcon = _ => new Border { Name = "TabPicture", Width = 10, Height = 10 };
        var control = new DockControl();
        dock.Attach(control);
        dock.SetTabIcons(true);
        var window = new Window { Width = 1200, Height = 800, Content = control };
        window.Show();
        try
        {
            dock.OpenTab("resource", "sprites:spr_a", false);
            dock.SetTabsHidden(true);
            await Settle();
            // No panel yet: the tabs must stay, or they would be lost.
            Assert.All(window.GetVisualDescendants().OfType<DocumentTabStrip>(), s => Assert.True(s.IsVisible));
            Assert.Contains(window.GetVisualDescendants().OfType<Border>(), b => b.Name == "TabPicture");

            dock.ShowPanel(StudioDock.OpenEditorsId);
            await Settle();
            Assert.NotNull(dock.Find<Tool>(StudioDock.OpenEditorsId));
            Assert.All(window.GetVisualDescendants().OfType<DocumentTabStrip>(), s => Assert.False(s.IsVisible));
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Border>(), b => b.Name == "TabPicture");

            // The panel closes: the strips come back with their pictures.
            dock.Factory.CloseDockable(dock.Find<Tool>(StudioDock.OpenEditorsId)!);
            await Settle();
            Assert.Null(dock.Find<Tool>(StudioDock.OpenEditorsId));
            Assert.All(window.GetVisualDescendants().OfType<DocumentTabStrip>(), s => Assert.True(s.IsVisible));
            Assert.Contains(window.GetVisualDescendants().OfType<Border>(), b => b.Name == "TabPicture");

            dock.ShowPanel(StudioDock.OpenEditorsId);
            dock.SetTabsHidden(false);
            await Settle();
            Assert.All(window.GetVisualDescendants().OfType<DocumentTabStrip>(), s => Assert.True(s.IsVisible));
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task ThePanelIsOffByDefaultOpensBesideTheExplorerAndComesBackWithTheLayout() => HeadlessApp.Run(async () =>
    {
        var dock = NewDock();
        var control = new DockControl();
        dock.Attach(control);
        var window = new Window { Width = 1200, Height = 800, Content = control };
        window.Show();
        try
        {
            Assert.Null(dock.Find<Tool>(StudioDock.OpenEditorsId));
            dock.ShowPanel(StudioDock.OpenEditorsId);
            await Settle();
            var tool = dock.Find<Tool>(StudioDock.OpenEditorsId)!;
            Assert.Equal("LeftDock", (tool.Owner as Dock.Model.Core.IDock)?.Id);
            Assert.Equal(Localization.Loc.Current["panel.openeditors"], tool.Title);

            var saved = dock.Save();
            var made = new List<string>();
            var other = new StudioDock(panel: id => { made.Add(id); return new TextBlock(); });
            other.Restore(saved);
            Assert.NotNull(other.Find<Tool>(StudioDock.OpenEditorsId));
            Assert.Contains(StudioDock.OpenEditorsId, made); // its content is made again from the id, like every panel

            dock.ApplyPreset("code"); // an open panel stays through a preset
            Assert.NotNull(dock.Find<Tool>(StudioDock.OpenEditorsId));

            dock.Reset();
            Assert.Null(dock.Find<Tool>(StudioDock.OpenEditorsId));
        }
        finally { window.Close(); }
    });
}
