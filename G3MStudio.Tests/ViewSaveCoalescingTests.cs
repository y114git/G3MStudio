using Avalonia.Threading;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

/// <summary>Tab and selection changes come in bursts; the view file is written once after the burst, and at once when the file closes.</summary>
public sealed class ViewSaveCoalescingTests
{
    [Fact]
    public async Task ABurstOfTabChangesWritesTheViewOnceLaterAndClosingTheFileWritesItAtOnce()
    {
        using var dir = new TempDir();
        string path;
        using (var data = CopyResourcesTests.Source()) path = TestData.Write(dir.File("data.win"), data);
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                await window.OpenAsync(path);
                Dispatcher.UIThread.RunJobs();
                var store = new ViewStateStore(window.Workspaces.UserData);
                var page = window.Workspaces.Current!.Data.EmbeddedTextures[0].Name.Content!;
                window.Docking.OpenTab("resource", "embeddedTextures:" + page, false);
                // checked before the dispatcher runs: a slow machine building the tab can pass the 400 ms pause inside RunJobs
                Assert.DoesNotContain(store.Load(path)?.Tabs ?? [], t => t.Key == "embeddedTextures:" + page); // not written inside the burst
                Dispatcher.UIThread.RunJobs();

                for (var i = 0; i < 100 && !(store.Load(path)?.Tabs.Any(t => t.Key == "embeddedTextures:" + page) ?? false); i++)
                {
                    await Task.Delay(20, TestContext.Current.CancellationToken);
                    Dispatcher.UIThread.RunJobs();
                }

                Assert.Contains(store.Load(path)!.Tabs, t => t.Key == "embeddedTextures:" + page);

                window.Docking.CloseTab(window.Docking.Tabs.Tabs[0].Id);
                Assert.True(window.Registry.Execute("file.close"));
                Assert.DoesNotContain(store.Load(path)!.Tabs, t => t.Key == "embeddedTextures:" + page); // the close flushed the state it had
            }
            finally
            {
                window.Close();
            }
        });
    }
}
