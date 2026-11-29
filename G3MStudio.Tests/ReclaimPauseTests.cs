using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

public sealed class ReclaimPauseTests(ITestOutputHelper output)
{
    private sealed class Node { public Node? Next; public long A; }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference Garbage() => new(new byte[4 << 20]);

    [Fact]
    public void ReclaimFreesGarbageWithoutALongPause()
    {
        // A live linked list of a few million objects makes a blocking compacting collection take long; a background one stops the process only briefly.
        Node? live = null;
        for (var i = 0; i < 3_000_000; i++) live = new Node { Next = live, A = i };
        var dead = Garbage();
        var pause = GC.GetTotalPauseDuration();
        var gen2 = GC.CollectionCount(2);
        ProcessMemory.Reclaim(false);
        var paused = (GC.GetTotalPauseDuration() - pause).TotalMilliseconds;
        output.WriteLine($"pause {paused:F1} ms");
        Assert.True(GC.CollectionCount(2) > gen2);
        // A background collection returns before it ends: on a busy machine the garbage is freed a moment later.
        Assert.True(SpinWait.SpinUntil(() => !dead.IsAlive, TimeSpan.FromSeconds(10)));
        Budget.AssertUnder(paused, 150, "pause of ProcessMemory.Reclaim", output);
        GC.KeepAlive(live);
    }
}
