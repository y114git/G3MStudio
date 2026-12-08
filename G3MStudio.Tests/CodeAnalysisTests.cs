using Avalonia.Threading;
using G3MLib.DataFile.Compiler;
using G3MStudio.Core.Workspace;
using G3MStudio.Editor;

namespace G3MStudio.Tests;

/// <summary>Settings > Code > Check all code after opening a file.</summary>
public sealed class CodeAnalysisTests
{
    private const string Broken = "gml_Script_probe", Clean = "gml_Script_clean";

    // One entry the code check finds a problem in (a local that is never read), one it finds none in.
    private static string WriteGame(TempDir dir)
    {
        using var data = TestData.Create(1, true);
        var group = new CodeImportGroup(data);
        group.QueueReplace(Broken, "var unused = 1;\nreturn 2;\n");
        group.QueueReplace(Clean, "return 3;\n");
        group.Import();
        return TestData.Write(dir.File("game.win"), data);
    }

    private static async Task Run(bool on, Func<MainWindow, Workspace, Task> body)
    {
        using var dir = new TempDir();
        var path = WriteGame(dir);
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                window.Workspaces.Settings.Update(x => x with { CodeAnalyzeOnOpen = on });
                await window.OpenAsync(path);
                await body(window, window.Workspaces.Current!);
            }
            finally
            {
                CodeAnalysis.Decompiled = null;
                window.Workspaces.Close();
                window.Close();
            }
        });
    }

    private static async Task Settle(Func<bool> done)
    {
        for (var i = 0; i < 3000 && !done(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        Assert.True(done(), "did not settle");
    }

    private static bool Unused(Workspace workspace) => workspace.Problems.All.Any(p => p.Source == Broken && p.Code == "G3M105");

    [Fact]
    public async Task WithTheSettingOffNothingRuns()
    {
        await Run(false, async (window, workspace) =>
        {
            Assert.Null(window.Analysis);
            for (var i = 0; i < 20; i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }

            Assert.Empty(workspace.Problems.All);
        });
    }

    [Fact]
    public async Task WithTheSettingOnTheProblemsOfEntriesNobodyOpenedAppear()
    {
        await Run(true, async (window, workspace) =>
        {
            var analysis = window.Analysis!;
            await Settle(() => analysis.Idle.IsCompleted);
            Assert.True(Unused(workspace));
            Assert.DoesNotContain(workspace.Problems.All, p => p.Source == Clean);
            Assert.False(window.AnalysisText.IsVisible); // the status line goes once the check is done

            // Turning the setting off stops it; what it found stays listed.
            window.Workspaces.Settings.Update(x => x with { CodeAnalyzeOnOpen = false });
            Assert.Null(window.Analysis);
            Assert.True(Unused(workspace));
        });
    }

    [Fact]
    public async Task ClosingTheFileStopsTheCheckAndTheModelWaitsForTheEntryInHand()
    {
        using var hit = new SemaphoreSlim(0);
        var release = new TaskCompletionSource();
        var seen = 0;
        await Run(false, async (window, workspace) =>
        {
            CodeAnalysis.Decompiled = (w, _) =>
            {
                if (!ReferenceEquals(w, workspace)) return;
                Interlocked.Increment(ref seen);
                hit.Release();
                release.Task.Wait(TimeSpan.FromSeconds(20));
            };
            window.Workspaces.Settings.Update(x => x with { CodeAnalyzeOnOpen = true }); // turned on with the file open, it starts too
            var analysis = window.Analysis!;
            await Settle(() => hit.CurrentCount > 0);

            window.Workspaces.Close();
            Assert.Null(window.Analysis);
            Assert.True(workspace.IsClosed);
            release.SetResult();
            await Settle(() => analysis.Idle.IsCompleted && !analysis.IsRunning);
            await Task.Delay(100, TestContext.Current.CancellationToken);
            Assert.True(seen <= 2, $"{seen} entries were read after the close"); // at most the ones the two workers held
        });
    }

    [Fact]
    public async Task AnEntryEditedWhileItIsCheckedShowsTheResultOfItsNewText()
    {
        using var dir = new TempDir();
        var path = WriteGame(dir);
        var userData = new UserData(dir.File("user"));
        using var workspace = await new WorkspaceService(userData, RecentFiles.Load(userData)).OpenAsync(path, null, TestContext.Current.CancellationToken);
        var release = new TaskCompletionSource();
        var held = new TaskCompletionSource();
        await HeadlessApp.Run(async () =>
        {
            CodeAnalysis.Decompiled = (w, entry) =>
            {
                if (!ReferenceEquals(w, workspace) || entry != Broken || !held.TrySetResult()) return;
                release.Task.Wait(TimeSpan.FromSeconds(20)); // the old text with the unused local was read; its result comes last
            };
            using var analysis = new CodeAnalysis(workspace, _ => false, workers: 2);
            try
            {
                await analysis.StartAsync();
                await Settle(() => held.Task.IsCompleted);

                Assert.True(workspace.Edit(new EditCodeCommand(Broken, "return 4;\n")));
                // The new text is checked by the other worker while the old read still waits.
                await Settle(() => analysis.Progress is var (done, total) && total > 0 && done == total - 1);
                Assert.False(Unused(workspace));
                release.SetResult();
                await Settle(() => analysis.Idle.IsCompleted && !analysis.IsRunning);
                Assert.False(Unused(workspace)); // the old result came after the new one and was dropped

                // An edit after the run that adds a problem shows it without opening the entry.
                Assert.True(workspace.Edit(new EditCodeCommand(Clean, "var spare = 1;\nreturn 5;\n")));
                await Settle(() => workspace.Problems.All.Any(p => p.Source == Clean && p.Code == "G3M105"));
            }
            finally
            {
                CodeAnalysis.Decompiled = null;
                release.TrySetResult();
            }
        });
    }
}
