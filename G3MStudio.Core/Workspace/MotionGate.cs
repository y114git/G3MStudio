namespace G3MStudio.Core.Workspace;

/// <summary>
/// Counts the running animations. Heavy background work (a collection, a working set trim, cache release) waits on it, because a pause or a burst of page faults
/// during a fade shows as dropped frames. The gate stays shut for a short tail after the last animation ends, so a toast that fades right after another one is covered too.
/// </summary>
public static class MotionGate
{
    public const int TailMs = 300;

    // An animation that never reports its end (its control was detached, its clock stopped) must not keep the gate shut: every run counts for at most this long.
    public const int StuckMs = 3000;

    private static int _active;
    private static long _quietAt;
    private static long _lastBegin;

    public static bool Busy => (Volatile.Read(ref _active) > 0 && Environment.TickCount64 - Interlocked.Read(ref _lastBegin) < StuckMs) || Environment.TickCount64 < Interlocked.Read(ref _quietAt);

    public static void Begin()
    {
        Interlocked.Exchange(ref _lastBegin, Environment.TickCount64);
        Interlocked.Increment(ref _active);
    }

    public static void End()
    {
        Interlocked.Exchange(ref _quietAt, Environment.TickCount64 + TailMs);
        if (Interlocked.Decrement(ref _active) < 0) Interlocked.Exchange(ref _active, 0);
    }

    /// <summary>Blocks the calling (background) thread until no animation runs, at most <paramref name="max"/>; true when it is idle.</summary>
    public static bool WaitIdle(TimeSpan max)
    {
        var until = Environment.TickCount64 + (long)max.TotalMilliseconds;
        while (Busy)
        {
            if (Environment.TickCount64 >= until) return false;
            Thread.Sleep(20);
        }

        return true;
    }
}
