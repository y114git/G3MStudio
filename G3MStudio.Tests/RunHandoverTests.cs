using G3MStudio.Core.Localization;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

/// <summary>Finding a game exe with any name, and keeping the run alive when a launcher (Steam) starts the game again.</summary>
public sealed class RunHandoverTests
{
    private static readonly HandoverTiming Fast = new(TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(10));

    /// <summary>Answers from a list of states, one per question, then the last one for good.</summary>
    private sealed class FakeProcesses(params bool[] answers) : IProcessList
    {
        public int Asked { get; private set; }

        public bool IsRunning(string exePath) => answers[Math.Min(Asked++, answers.Length - 1)];
    }

    [Fact]
    public void AnExeWithADollarPrefixIsPickedAndHelpersAreSkipped()
    {
        string[] files = ["/g/$while_1.exe", "/g/unins000.exe", "/g/vc_redist.x64.exe", "/g/UnityCrashHandler64.exe", "/g/dxsetup.exe", "/g/steam_api64.dll"];
        var (chosen, candidates) = RunLocator.PickExe(files, "/g/data.win", "while_1");
        Assert.Equal("/g/$while_1.exe", chosen);
        Assert.Equal(["/g/$while_1.exe"], candidates);
        Assert.Equal("/g/$while_1.exe", RunLocator.PickExe(files, "/g/data.win", null).Chosen); // the only exe left after the helpers
    }

    [Theory]
    [InlineData("My Game.EXE", "my game")]
    [InlineData("Игра.exe", "игра")]
    [InlineData("héros 2.exe", "Héros_2")]
    public void SpacesUnicodeAndUpperCaseExtensionsMatch(string file, string game)
    {
        var (chosen, _) = RunLocator.PickExe(["/g/" + file, "/g/other tool.exe"], "/g/data.win", game);
        Assert.Equal("/g/" + file, chosen);
    }

    [Fact]
    public void SeveralUnrelatedExesAreOfferedNotGuessed()
    {
        var (chosen, candidates) = RunLocator.PickExe(["/g/zeta.exe", "/g/alpha.exe", "/g/crashpad_handler.exe"], "/g/data.win", "nothing");
        Assert.Null(chosen);
        Assert.Equal(["/g/alpha.exe", "/g/zeta.exe"], candidates);
        Assert.Empty(RunLocator.PickExe(["/g/unins000.exe"], "/g/data.win", null).Candidates);
    }

    [Fact]
    public void ADataFolderNameCountsAsAMatch()
    {
        Assert.Equal("/g/Pizza Tower/PizzaTower.exe", RunLocator.PickExe(["/g/Pizza Tower/PizzaTower.exe", "/g/Pizza Tower/x.exe"], "/g/Pizza Tower/data.win", null).Chosen);
    }

    [Fact]
    public void OnLinuxAnExeWithAnyNameStartsThroughTheCompatTool()
    {
        var probe = new FakeProbe().File("/g/data.win").File("/g/$while_1.EXE");
        Assert.Equal("/g/$while_1.EXE", CompatRun.FindExe(probe, "/g/data.win", "while_1"));
        Assert.Equal("/g/$while_1.EXE", CompatRun.FindExe(probe, "/g/data.win", null)); // the only exe
        Assert.Null(CompatRun.FindExe(probe.File("/g/b.exe"), "/g/data.win", "other")); // two unrelated ones: the window asks
    }

    [Fact]
    public void FindOnWindowsTakesTheRenamedExeAndCandidatesListThem()
    {
        if (!OperatingSystem.IsWindows()) return; // other systems start a .exe through the compat path above
        using var dir = new TempDir();
        var data = dir.File("data.win");
        File.WriteAllText(dir.File("$while_1.exe"), "");
        File.WriteAllText(dir.File("unins000.exe"), "");
        Assert.Equal(dir.File("$while_1.exe"), RunLocator.Find(data, "while_1"));
        Assert.Equal(RunnerCheck.Known, RunLocator.CheckFound(dir.File("$while_1.exe"), data, "while_1"));
        File.WriteAllText(dir.File("second.exe"), "");
        Assert.Equal(dir.File("$while_1.exe"), RunLocator.Find(data, "while_1")); // a name match wins
        Assert.Null(RunLocator.Find(data, "unrelated"));
        Assert.Equal(2, RunLocator.Candidates(data, "unrelated").Count);
    }

    [Fact]
    public async Task AGameThatShowsAgainInTheGraceWindowIsWaitedFor()
    {
        var processes = new FakeProcesses(false, false, true);
        Assert.True(await RunHandover.RelaunchedAsync(processes, "/g/a.exe", TimeSpan.FromSeconds(1), Fast, TestContext.Current.CancellationToken));
        Assert.Equal(3, processes.Asked);
    }

    [Fact]
    public async Task WithoutARelaunchOrAfterALongRunNothingWaits()
    {
        Assert.False(await RunHandover.RelaunchedAsync(new FakeProcesses(false), "/g/a.exe", TimeSpan.FromSeconds(1), Fast, TestContext.Current.CancellationToken));
        var long_ = new FakeProcesses(true);
        Assert.False(await RunHandover.RelaunchedAsync(long_, "/g/a.exe", TimeSpan.FromSeconds(60), Fast, TestContext.Current.CancellationToken));
        Assert.Equal(0, long_.Asked);
    }

    [Fact]
    public async Task TheWaitEndsWithTheProcessOrWhenItIsCancelled()
    {
        var processes = new FakeProcesses(true, true, false);
        await RunHandover.WaitEndAsync(processes, "/g/a.exe", Fast, TestContext.Current.CancellationToken);
        Assert.Equal(3, processes.Asked);
        using var cts = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunHandover.WaitEndAsync(new FakeProcesses(true), "/g/a.exe", Fast, cts.Token));
    }

    private static RunSpec QuickGame(string data) =>
        OperatingSystem.IsWindows() ? new RunSpec("cmd.exe", data, "/s /c \"exit 0\"") : new RunSpec("sh", data, "-c \"exit 0\" {data}");

    [Fact]
    public async Task TheRunStaysOpenUntilTheRelaunchedGameEnds()
    {
        using var dir = new TempDir();
        var processes = new FakeProcesses(true, true, true, false);
        var live = new LiveRun { Handover = HandoverMode.Wait, Processes = processes, Timing = Fast };
        var told = new List<string>();
        live.HandoverWaiting += _ => told.Add("waiting");
        live.HandedOver += _ => told.Add("handed");
        live.Finished += e => told.Add("finished " + e.Code);
        Assert.True(await live.StartAsync(() => Task.FromResult<RunSpec?>(QuickGame(dir.File("d.win")))));
        await live.WaitIdleAsync();
        Assert.Equal(["waiting", "handed", "finished 0"], told);
        Assert.Equal(4, processes.Asked); // the copy is removed on Finished, which came after the last process ended
    }

    [Fact]
    public async Task WithoutARelaunchTheRunEndsAtOnceAndDoNotWaitNeverLooks()
    {
        using var dir = new TempDir();
        var none = new FakeProcesses(false);
        var live = new LiveRun { Handover = HandoverMode.Wait, Processes = none, Timing = Fast };
        var handed = false;
        live.HandedOver += _ => handed = true;
        await live.StartAsync(() => Task.FromResult<RunSpec?>(QuickGame(dir.File("d.win"))));
        await live.WaitIdleAsync();
        Assert.False(handed);
        Assert.Equal(RunState.Idle, live.State);

        var never = new FakeProcesses(true);
        var off = new LiveRun { Handover = HandoverMode.DoNotWait, Processes = never, Timing = Fast };
        await off.StartAsync(() => Task.FromResult<RunSpec?>(QuickGame(dir.File("d.win"))));
        await off.WaitIdleAsync();
        Assert.Equal(0, never.Asked);
    }

    [Fact]
    public async Task StopEndsTheWaitForARelaunchedGame()
    {
        using var dir = new TempDir();
        var live = new LiveRun { Handover = HandoverMode.Wait, Processes = new FakeProcesses(true), Timing = Fast };
        RunExit? exit = null;
        live.Finished += e => exit = e;
        var handed = new TaskCompletionSource();
        live.HandedOver += _ => handed.TrySetResult();
        await live.StartAsync(() => Task.FromResult<RunSpec?>(QuickGame(dir.File("d.win"))));
        await handed.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await live.StopAsync();
        Assert.True(exit!.Stopped);
        Assert.Equal(RunState.Idle, live.State);
    }

    [Fact]
    public void TheHandoverSettingDefaultsToWaitAndSurvivesASave()
    {
        using var dir = new TempDir();
        var user = new UserData(dir.File("user"));
        using (var store = new SettingsStore(user))
        {
            Assert.Equal(HandoverMode.Wait, store.Current.RunHandover);
            store.Update(x => x with { RunHandover = HandoverMode.DoNotWait });
        }

        using var again = new SettingsStore(user);
        Assert.Equal(HandoverMode.DoNotWait, again.Current.RunHandover);
    }

    [Fact]
    public void SteamLibrariesAreRecognisedInTheGameFolder()
    {
        using var dir = new TempDir();
        Assert.False(RunHandover.UsesSteam(dir.File("")));
        File.WriteAllText(dir.File("Steamworks_x64.dll"), "");
        Assert.True(RunHandover.UsesSteam(dir.File("")));
    }

    [Fact]
    public void TheNewTextsExistInEverySupportedLanguage()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "G3MStudio.slnx"))) dir = dir.Parent;
        var files = Directory.GetFiles(Path.Combine(dir!.FullName, "G3MStudio.Core", "Languages"), "lang_*.json");
        Assert.Equal(7, files.Length);
        foreach (var file in files)
        {
            using var stream = File.OpenRead(file);
            var texts = Localizer.Flatten(stream);
            foreach (var key in new[] { "run.pickExe", "run.handedOver", "run.steamHint", "live.handoverLabel", "live.handover.Wait", "live.handover.DoNotWait" })
                Assert.True(texts.TryGetValue(key, out var text) && text.Length > 0, file + " lacks " + key);
        }
    }
}
