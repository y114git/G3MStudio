using G3MLib.DataFile;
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

    // The file opened without a window, for the checks that drive CodeAnalysis themselves.
    private static async Task Direct(Func<Workspace, Task> body)
    {
        using var dir = new TempDir();
        var path = WriteGame(dir);
        var userData = new UserData(dir.File("user"));
        using var workspace = await new WorkspaceService(userData, RecentFiles.Load(userData)).OpenAsync(path, null, TestContext.Current.CancellationToken);
        await HeadlessApp.Run(() => body(workspace));
    }

    private static int TopLevel(Workspace workspace) => workspace.Data.Code.Count(c => c.ParentEntry is null);

    // With one worker, an entry queued while the worker is leaving must still be checked.
    [Fact]
    public async Task WithOneWorkerEveryEditIsCheckedAndTheRunEnds()
    {
        await Direct(async workspace =>
        {
            using var analysis = new CodeAnalysis(workspace, _ => false, workers: 1);
            await analysis.StartAsync();
            await Settle(() => analysis.Idle.IsCompleted && !analysis.IsRunning);
            for (var round = 0; round < 20; round++)
            {
                var spare = round % 2 == 0;
                Assert.True(workspace.Edit(new EditCodeCommand(Clean, spare ? "var spare = 1;\nreturn 5;\n" : "return 5;\n")));
                await Settle(() => !analysis.IsRunning && analysis.Idle.IsCompleted && workspace.Problems.All.Any(p => p.Source == Clean && p.Code == "G3M105") == spare);
            }
        });
    }

    [Fact]
    public async Task AnEntryThatCanNoLongerBeCheckedLosesTheRowsOfItsOlderText()
    {
        await Direct(async workspace =>
        {
            using var analysis = new CodeAnalysis(workspace, _ => false, workers: 2);
            await analysis.StartAsync();
            await Settle(() => analysis.Idle.IsCompleted && !analysis.IsRunning && Unused(workspace));
            // Longer than the live check takes: it is checked on Apply, so the scan has nothing to show for it.
            var text = "var unused = 1;\n" + string.Concat(Enumerable.Repeat("x = 1;\n", EditorOptions.LiveCheckMaxChars / 6)) + "return 2;\n";
            Assert.True(workspace.Edit(new EditCodeCommand(Broken, text)));
            await Settle(() => !analysis.IsRunning && analysis.Idle.IsCompleted && !Unused(workspace));
        });
    }

    // A macro declared in one entry can change what every other entry may use: the edit touches one entry, but every entry is checked again.
    [Fact]
    public async Task ANewDeclarationChecksEveryEntryAgain()
    {
        await Direct(async workspace =>
        {
            using var analysis = new CodeAnalysis(workspace, _ => false, workers: 2);
            await analysis.StartAsync();
            await Settle(() => analysis.Idle.IsCompleted && !analysis.IsRunning);
            var seen = new List<(int, int)>();
            analysis.ProgressChanged += () => seen.Add(analysis.Progress);
            Assert.True(workspace.Edit(new EditCodeCommand(Broken, "#macro MY_VALUE 3\nreturn MY_VALUE;\n")));
            // The reports after the edit: a run of the edited entry alone counts 1, a run of every entry at least all of them (the edited one may come twice when the runs overlap).
            await Settle(() => seen.Any(p => p.Item2 >= TopLevel(workspace)) && seen[^1].Item1 == seen[^1].Item2 && !analysis.IsRunning);
        });
    }

    [Fact]
    public async Task AStoppedCheckEndsItsRunAndIgnoresLaterEdits()
    {
        await Direct(async workspace =>
        {
            var analysis = new CodeAnalysis(workspace, _ => false, workers: 1);
            await analysis.StartAsync();
            analysis.Dispose();
            analysis.Dispose(); // a second stop does nothing
            Assert.True(analysis.Idle.IsCompleted);
            Assert.True(workspace.Edit(new EditCodeCommand(Clean, "var spare = 1;\nreturn 5;\n")));
            for (var i = 0; i < 30; i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }

            Assert.False(analysis.IsRunning);
            Assert.DoesNotContain(workspace.Problems.All, p => p.Source == Clean);
        });
    }

    // The code check context reads the model under the read lock; a save holding the write lock must not freeze the window while the check starts.
    [Fact]
    public async Task StartingWhileAnEditHoldsTheModelDoesNotWaitOnTheUiThread()
    {
        await Direct(async workspace =>
        {
            await GmlProjectSymbols.ReadyAsync(workspace);
            var held = new TaskCompletionSource();
            var release = new TaskCompletionSource();
            var writer = Task.Run(() =>
            {
                using (workspace.Lock.Write())
                {
                    held.SetResult();
                    release.Task.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                }
            }, TestContext.Current.CancellationToken);
            await held.Task;
            using var analysis = new CodeAnalysis(workspace, _ => false, workers: 1);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var start = analysis.StartAsync();
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"the UI thread waited {watch.Elapsed.TotalMilliseconds:0} ms");
            release.SetResult();
            await writer;
            await start;
            await Settle(() => analysis.Idle.IsCompleted && !analysis.IsRunning && Unused(workspace));
        });
    }

    // The links are checked again after an edit, so a link broken later shows up too.
    [Fact]
    public async Task TheLinksAreCheckedAgainAfterAnEdit()
    {
        await Direct(async workspace =>
        {
            using var analysis = new CodeAnalysis(workspace, _ => false, workers: 1);
            await analysis.StartAsync();
            await Settle(() => analysis.Idle.IsCompleted && !analysis.IsRunning);
            Assert.DoesNotContain(workspace.Problems.All, p => p.Code == "CODE.ParentLacksChild");
            using (workspace.Lock.Write())
            {
                var parent = workspace.Data.Code.First(c => c.ParentEntry is null);
#pragma warning disable CA2000 // the data model owns what is added to it
                workspace.Data.Code.Add(new G3MLib.DataFile.Models.GameMakerCode { Name = workspace.Data.Strings.MakeString("gml_Script_probe_child"), ParentEntry = parent });
#pragma warning restore CA2000
            }

            Assert.True(workspace.Edit(new EditCodeCommand(Clean, "return 6;\n")));
            await Settle(() => workspace.Problems.All.Any(p => p.Code == "CODE.ParentLacksChild"));
        });
    }
}
