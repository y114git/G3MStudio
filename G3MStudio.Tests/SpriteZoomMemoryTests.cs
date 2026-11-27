using Avalonia.Threading;
using Avalonia.VisualTree;
using G3MStudio.Core.Workspace;
using G3MStudio.Editor;

#pragma warning disable CA2000 // windows made for a walk only

namespace G3MStudio.Tests;

public sealed class SpriteZoomMemoryTests
{
    [Fact]
    public async Task ASpriteEditorOpensAtTheZoomTheLastOneWasLeftAt()
    {
        using var dir = new TempDir();
        string path;
        using (var data = TestData.Create(0))
        {
            TestData.AddPage(data);
            SpriteTemplate.Create(data, "spr_a");
            path = TestData.Write(dir.File("data.win"), data);
        }

        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            window.Show();
            try
            {
                await window.OpenAsync(path);
                SpriteEditorView Open()
                {
                    window.Docking.OpenTab("resource", "sprites:spr_a", false);
                    Dispatcher.UIThread.RunJobs();
                    return window.GetVisualDescendants().OfType<SpriteEditorView>().Single();
                }

                var first = Open();
                first.Tools.Canvas.Zoom = 3;
                window.Docking.CloseTab(window.Docking.Tabs.Tabs.Single().Id, true);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(3, Open().Tools.Canvas.Zoom);
            }
            finally { window.Close(); }
        });
    }
}
