using G3MStudio.Core.Settings;

namespace G3MStudio.Core.Workspace;

/// <summary>Background work that nobody awaits: the exception is observed and reported, never left for the finalizer thread.</summary>
public static class UiTask
{
    private static int _hooked;

    /// <summary>Observes the task. A cancellation is an answer, not a failure; any other exception goes to <see cref="FailureReport"/>.</summary>
    public static void Forget(this Task task, string area = "task.background")
    {
        if (task.IsCompletedSuccessfully) return;
        _ = task.ContinueWith(static (t, state) =>
        {
            if (t.Exception is { } all && all.Flatten().InnerExceptions.Where(e => e is not OperationCanceledException).ToList() is { Count: > 0 } failures)
                foreach (var failure in failures) Observed?.Invoke(failure, state as string ?? "");
        }, area, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously | TaskContinuationOptions.NotOnRanToCompletion, TaskScheduler.Default);
    }

    /// <summary>Background work nobody waits for ran out of memory: the window says so, since no one else will.</summary>
    public static event Action? RanOutOfMemory;

    /// <summary>Test seam; the default reports.</summary>
    internal static Action<Exception, string>? Observed { get; set; } = Report;

    // Running out of memory is the computer being full, not a fault to report.
    private static void Report(Exception e, string area)
    {
        if (OutOfMemory.Is(e)) RanOutOfMemory?.Invoke();
        else FailureReport.Report(e, area);
    }

    /// <summary>Runs the work on the pool; the result is observed like <see cref="Forget"/>.</summary>
    public static void Run(Func<CancellationToken, Task> work, CancellationToken cancel, string area = "task.background") => Task.Run(() => work(cancel), cancel).Forget(area);

    /// <summary>Reports the tasks nobody observed (a fire and forget that was not wrapped), once per process.</summary>
    public static void HookUnobserved()
    {
        if (Interlocked.Exchange(ref _hooked, 1) == 1) return;
        TaskScheduler.UnobservedTaskException += static (_, e) =>
        {
            e.SetObserved();
            foreach (var inner in e.Exception.Flatten().InnerExceptions)
                if (inner is not OperationCanceledException) Report(inner, "task.unobserved");
        };
    }
}
