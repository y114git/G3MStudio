using G3MLib.DataFile;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

public sealed class BackgroundEditTests
{
    private sealed class Probe(Action? apply = null, Action? revert = null) : EditCommand
    {
        public override string Kind => "probe";

        public override string Editor => "probe";

        public override IReadOnlyDictionary<string, string> Args { get; } = new Dictionary<string, string>();

        public override void Apply(GameMakerData data) => apply?.Invoke();

        public override void Revert(GameMakerData data) => revert?.Invoke();
    }

    private static async Task<Workspace> Open(TempDir dir)
    {
        var userData = new UserData(dir.File("user"));
        return await new WorkspaceService(userData, RecentFiles.Load(userData)).OpenAsync(TestData.WriteSample(dir, objects: 1), cancellationToken: TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AnEditMadeWhileABackgroundEditRunsIsAppliedWhenItEnds()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir);
        using var gate = new ManualResetEventSlim();
        var running = workspace.EditInBackground(new Probe(apply: () => gate.Wait(TimeSpan.FromSeconds(10))));
        Assert.False(workspace.Edit(ResourceTemplates.New(workspace.Data, "paths", "pth_during")));
        gate.Set();
        await running.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Contains(workspace.Data.Paths, p => p.Name.Content == "pth_during");
    }

    [Fact]
    public async Task ACopyChangesTheModelOnlyWhileNoProjectExportReadsIt()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir);
        var pipeline = new SavePipeline(new UserData(dir.File("user2")));
        var changed = false;
        var undone = false;

        await workspace.TemporaryChange.WaitAsync(TestContext.Current.CancellationToken); // as a project export holds it
        var copy = workspace.SaveCopyAsync(pipeline, dir.File("copy.win"), changeModel: () =>
        {
            changed = true;
            return () => undone = true;
        }, cancellationToken: TestContext.Current.CancellationToken);
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.False(changed);
        workspace.TemporaryChange.Release();

        Assert.True((await copy.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).Saved);
        Assert.True(changed);
        Assert.True(undone);
        Assert.Equal(1, workspace.TemporaryChange.CurrentCount);
    }

    [Fact]
    public async Task ReopeningTheFileDuringABackgroundEditWaitsForItInsteadOfFailing()
    {
        using var dir = new TempDir();
        var userData = new UserData(dir.File("user"));
        var service = new WorkspaceService(userData, RecentFiles.Load(userData));
        var path = TestData.WriteSample(dir, objects: 1);
        var workspace = await service.OpenAsync(path, cancellationToken: TestContext.Current.CancellationToken);
        using var gate = new ManualResetEventSlim();
        var running = workspace.EditInBackground(new Probe(apply: () => gate.Wait(TimeSpan.FromSeconds(10))));

        var reopen = service.OpenAsync(path, cancellationToken: TestContext.Current.CancellationToken);
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.False(reopen.IsCompleted);
        gate.Set();

        await running.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        using var again = await reopen.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Same(again, service.Current);
    }

    [Fact]
    public async Task ClosingTheFileDuringABackgroundEditLetsItFinishBeforeTheModelIsReleased()
    {
        using var dir = new TempDir();
        var workspace = await Open(dir);
        using var gate = new ManualResetEventSlim();
        var running = workspace.EditInBackground(new Probe(apply: () => gate.Wait(TimeSpan.FromSeconds(10))));
        workspace.Dispose();
        gate.Set();
        await running.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.True(workspace.IsClosed);
    }

    [Fact]
    public async Task ProbingReportsAnyExceptionAsAFailureAndStaysUsable()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir);
        var crash = new Probe(apply: () => throw new FormatException("boom"));
        var stuck = new Probe(revert: () => throw new ArgumentOutOfRangeException("no way back"));
        var fine = new Probe();
        var failures = await workspace.ProbeInBackground([crash, fine, stuck]);
        Assert.Equal([crash, stuck], failures.Select(f => f.Command));
        Assert.False(workspace.History.Frozen);
        Assert.True(workspace.Edit(ResourceTemplates.New(workspace.Data, "paths", "pth_after")));
    }

    [Fact]
    public async Task ASaveWaitsForABackgroundEditThatIsStillChangingTheModel()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir);
        using var gate = new ManualResetEventSlim();
        var running = workspace.EditInBackground(new Probe(apply: () => gate.Wait(TimeSpan.FromSeconds(10))));
        var pipeline = new SavePipeline(new UserData(dir.File("user2")));
        var saving = workspace.SaveAsync(pipeline, cancellationToken: TestContext.Current.CancellationToken);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.False(saving.IsCompleted); // the save waits for the edit that is still changing the model
        Assert.True(workspace.History.Frozen);
        Assert.False(workspace.Edit(ResourceTemplates.New(workspace.Data, "paths", "pth_during")));
        gate.Set();
        Assert.True((await saving.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).Saved);
        await running.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.False(workspace.History.Frozen);
        Assert.Contains(workspace.Data.Paths, p => p.Name.Content == "pth_during");
    }

    [Fact]
    public async Task AQueuedEditThatThrowsAnythingIsReportedAndTheNextOneStillRuns()
    {
        using var dir = new TempDir();
        using var workspace = await Open(dir);
        var failed = new List<Exception>();
        workspace.QueuedEditFailed += (_, e) => failed.Add(e);
        using var gate = new ManualResetEventSlim();
        var running = workspace.EditInBackground(new Probe(apply: () => gate.Wait(TimeSpan.FromSeconds(10))));
        Assert.False(workspace.Edit(new Probe(apply: () => throw new KeyNotFoundException("queued"))));
        Assert.False(workspace.Edit(ResourceTemplates.New(workspace.Data, "paths", "pth_after")));
        gate.Set();
        await running.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.IsType<KeyNotFoundException>(Assert.Single(failed));
        Assert.Contains(workspace.Data.Paths, p => p.Name.Content == "pth_after");
        Assert.False(workspace.History.Frozen);
    }
}
