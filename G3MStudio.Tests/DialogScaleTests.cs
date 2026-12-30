using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using G3MStudio.Theme;

namespace G3MStudio.Tests;

/// <summary>A dialog keeps the interface scale after its entrance animation: the animation must not wipe the scale transform of the sizing host.</summary>
public sealed class DialogScaleTests
{
    [Theory]
    [InlineData(100)]
    [InlineData(150)]
    [InlineData(200)]
    public Task WrappingInASelfSizingDialogSettlesWithOrWithoutAScrollBar(int scale) => HeadlessApp.Run(() =>
    {
        using var dir = new TempDir();
        var owner = TabsWorkspaceTests.NewWindow(dir);
        var dialog = new Window { Width = 360, SizeToContent = SizeToContent.Height };
        try
        {
            owner.Workspaces.Settings.Update(s => s with { UiScale = scale });
            var text = new TextBlock { Text = string.Join(' ', Enumerable.Repeat("Wrap this line", 14)), TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            DialogFrame.Show(dialog, text, [DialogFrame.Close(dialog)], scroll: DialogScroll.Vertical);
            var passes = 0;
            dialog.LayoutUpdated += (_, _) => Assert.InRange(++passes, 1, 32);
            dialog.Show(owner);
            var viewer = dialog.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "DialogScroll");
            for (var i = 0; i < 12; i++)
            {
                passes = 0;
                dialog.Width = (320 + i * 3.25) * scale / 100;
                dialog.MaxHeight = (410 + i * 0.25) * scale / 100;
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();
                Assert.True(viewer.Extent.Height <= viewer.Viewport.Height + 0.5);
                var width = viewer.Viewport.Width;
                passes = 0;
                dialog.MaxHeight = (105 + i * 0.25) * scale / 100;
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();
                Assert.True(viewer.Extent.Height > viewer.Viewport.Height);
                Assert.Equal(width, viewer.Viewport.Width, 0.5);
            }
        }
        finally
        {
            dialog.Close();
            owner.Close();
        }
    });

    [Fact]
    public async Task TheNameStaysSelectedWhenSomethingTakesTheSelectionAsTheDialogOpens()
    {
        using var dir = new TempDir();
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                var dialog = new RenameWindow("spr_a", _ => null);
                TextBox Field() => dialog.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "NewName");
                // As a phone's closing menu does: it takes the focus, which drops the selection, after the dialog made it.
                dialog.Opened += (_, _) => Field().SelectionStart = Field().SelectionEnd = 0;
                _ = dialog.AskAsync(window);
                for (var i = 0; i < 5; i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(10);
                }

                Assert.Equal("spr_a", Field().SelectedText);
                dialog.Close();
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task TheEntranceAnimationOfADialogLeavesItsInterfaceScaleInPlace()
    {
        using var dir = new TempDir();
        await HeadlessApp.Run(async () =>
        {
            Motion.TimedInHeadless = true;
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                window.Workspaces.Settings.Update(s => s with { UiScale = 95 });
                var dialog = new RenameWindow("spr_a", _ => null);
                _ = dialog.AskAsync(window);
                for (var i = 0; i < 60 && Motion.Active > 0; i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(10);
                }

                var host = dialog.GetVisualDescendants().OfType<LayoutTransformControl>().First();
                var transform = Assert.IsType<Avalonia.Media.Transform>(host.Child!.RenderTransform, exactMatch: false);
                Assert.Equal(0.95, transform.Value.M11, 2);
                dialog.Close();
            }
            finally
            {
                Motion.TimedInHeadless = false;
                window.Close();
            }
        });
    }
}
