using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

[Collection("UiTask")]
public sealed class UiTaskTests
{
    // A test that expects a report waits for it as long as a slow machine needs; one that expects none waits only briefly.
    private static async Task<List<(Exception Error, string Area)>> Collect(Func<Task> start, bool expectReport = false)
    {
        var seen = new List<(Exception, string)>();
        var previous = UiTask.Observed;
        var done = new TaskCompletionSource();
        UiTask.Observed = (e, area) => { lock (seen) seen.Add((e, area)); done.TrySetResult(); };
        try
        {
            await start();
            try { await done.Task.WaitAsync(TimeSpan.FromMilliseconds(expectReport ? 10_000 : 300)); }
            catch (TimeoutException) { } // nothing was reported, which is the answer a test may want
            return seen;
        }
        finally
        {
            UiTask.Observed = previous;
        }
    }

    [Fact]
    public async Task AFailedTaskIsReportedOnceWithItsArea()
    {
        var seen = await Collect(() =>
        {
            Task.Run(static () => throw new InvalidOperationException("boom")).Forget("test.area");
            return Task.CompletedTask;
        }, expectReport: true);
        var (error, area) = Assert.Single(seen);
        Assert.Equal("test.area", area);
        Assert.IsType<InvalidOperationException>(error);
    }

    [Fact]
    public async Task ACancelledTaskIsNotAFailure()
    {
        using var source = new CancellationTokenSource();
        var seen = await Collect(async () =>
        {
            var gate = new TaskCompletionSource();
            UiTask.Run(async token => { await gate.Task.WaitAsync(token); }, source.Token);
            await source.CancelAsync();
            await Task.Delay(100);
        });
        Assert.Empty(seen);
    }

    [Fact]
    public async Task RunReturnsBeforeTheWorkEndsAndObservesItsFailure()
    {
        var gate = new TaskCompletionSource();
        var returned = false;
        var seen = await Collect(async () =>
        {
            UiTask.Run(async _ => { await gate.Task; throw new IOException("late"); }, CancellationToken.None, "test.run");
            returned = true;
            gate.SetResult();
            await Task.CompletedTask;
        }, expectReport: true);
        Assert.True(returned);
        Assert.IsType<IOException>(Assert.Single(seen).Error);
    }

    [Fact]
    public async Task ASuccessfulTaskReportsNothing()
    {
        var seen = await Collect(() => { Task.Run(static () => { }).Forget(); return Task.Delay(50); });
        Assert.Empty(seen);
    }
}
