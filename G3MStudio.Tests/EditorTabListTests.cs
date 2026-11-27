using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;
using Dock.Model.Core;
using G3MStudio.Docking;

namespace G3MStudio.Tests;

public sealed class EditorTabListTests
{
    [Fact]
    public Task TheTabListSitsAtTheChosenSideWithTheChosenWidthAndNewGroupsFollow() => HeadlessApp.Run(async () =>
    {
        var dock = new StudioDock(editor: tab => new TextBlock { Text = tab.Key });
        var control = new DockControl();
        dock.Attach(control);
        var window = new Window { Width = 1400, Height = 900, Content = control };
        window.Show();
        try
        {
            dock.OpenTab("resource", "sprites:spr_a", false);
            dock.OpenTab("resource", "sprites:spr_b", false);
            dock.SetTabList(DocumentTabLayout.Right, 200);
            for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }

            Assert.All(dock.Groups(), g => Assert.Equal(DocumentTabLayout.Right, g.TabsLayout));
            var strip = window.GetVisualDescendants().OfType<DocumentTabStrip>().First();
            Assert.Equal(200, strip.Width);

            dock.SplitTab(dock.Documents().First().Id, DockOperation.Right);
            Assert.All(dock.Groups(), g => Assert.Equal(DocumentTabLayout.Right, g.TabsLayout));

            dock.SetTabList(DocumentTabLayout.Top, 200);
            for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
            Assert.All(dock.Groups(), g => Assert.Equal(DocumentTabLayout.Top, g.TabsLayout));
            Assert.All(window.GetVisualDescendants().OfType<DocumentTabStrip>(), s => Assert.True(double.IsNaN(s.Width)));
        }
        finally { window.Close(); }
    });

    [Fact]
    public Task TabsShowTheirPictureOnlyWhenAsked() => HeadlessApp.Run(async () =>
    {
        var dock = new StudioDock(editor: tab => new TextBlock { Text = tab.Key }) { TabIcon = _ => new Border { Name = "TabPicture", Width = 10, Height = 10 } };
        var control = new DockControl();
        dock.Attach(control);
        var window = new Window { Width = 1400, Height = 900, Content = control };
        window.Show();
        try
        {
            dock.OpenTab("resource", "sprites:spr_a", false);
            for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Border>(), b => b.Name == "TabPicture");

            dock.SetTabIcons(true);
            for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
            Assert.Contains(window.GetVisualDescendants().OfType<Border>(), b => b.Name == "TabPicture");

            dock.SetTabIcons(false);
            for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Border>(), b => b.Name == "TabPicture");
        }
        finally { window.Close(); }
    });
}
