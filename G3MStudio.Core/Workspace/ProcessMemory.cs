using System.Runtime;
using System.Runtime.InteropServices;

namespace G3MStudio.Core.Workspace;

/// <summary>
/// Gives memory back to the system after a big release (a file or the last tab closed). The collector decommits free pages by itself only slowly, and native
/// buffers (bitmaps, decoders) are freed by finalizers, so one explicit round does what the idle program would take minutes to do.
/// </summary>
public static partial class ProcessMemory
{
    // Managed heap bytes from which a blocking collection that compacts the large object heap is worth its pause.
    public const long CompactLohAbove = 1L << 30;

    // The longest a reclaim waits for animations to end; a run that never ends must not hold memory back for good.
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Collects twice around the finalizers (the first pass queues the native owners, the second frees what they held) and, with <paramref name="trim"/>, trims
    /// the working set. The collections run in the background, so the process is not stopped; only a really big heap also gets a blocking one that compacts the
    /// large object heap. Blocking for the caller: run it off the UI thread.
    /// </summary>
    public static void Reclaim(bool trim = true, bool blocking = false)
    {
        MotionGate.WaitIdle(MaxWait); // a collection or a trim during a fade drops frames
        CollectGen2(blocking);
        GC.WaitForPendingFinalizers();
        CollectGen2(blocking);
        if (trim) TrimWorkingSet();
    }

    /// <summary>
    /// One full collection. A background one (a few ms of pause, but on a big heap it runs for seconds) unless <paramref name="blocking"/> asks for the result at once,
    /// as a caller does that waits on a progress window anyway. A heap past <see cref="CompactLohAbove"/> always gets a blocking collection that compacts the large object heap.
    /// </summary>
    public static void CollectGen2(bool blocking = false)
    {
        var big = GC.GetTotalMemory(false) >= CompactLohAbove;
        // The Mono runtime of Android and iOS has no compaction mode and throws for one; that crash ended the app.
        if (big && !Commands.AppCommands.Mobile) GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        if (big || blocking)
        {
            GC.Collect(2, GCCollectionMode.Forced, true, big);
            return;
        }

        var before = GC.CollectionCount(2);
        GC.Collect(2, GCCollectionMode.Forced, false);
        // The finalizers of the dead objects are queued when the background pass ends, so wait for it (a blocking collector has already finished).
        for (var i = 0; i < 1000 && GC.CollectionCount(2) == before; i++) Thread.Sleep(10);
    }

    /// <summary>Off in the headless tests: a trim of the whole test process, run by every window's timer, makes the UI thread fault its pages back in, which on a loaded Windows runner takes seconds and shows up as a frozen window in a test that has nothing to do with memory.</summary>
    public static bool TrimsWorkingSet { get; set; } = true;

    /// <summary>Asks the system to take back the pages of this process that nothing touches now; they come back on demand. A no-op outside Windows.</summary>
    public static void TrimWorkingSet()
    {
        MotionGate.WaitIdle(MaxWait);
        if (TrimsWorkingSet && OperatingSystem.IsWindows()) _ = K32EmptyWorkingSet(GetCurrentProcess());
    }

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial IntPtr GetCurrentProcess();

    [LibraryImport("kernel32.dll", EntryPoint = "K32EmptyWorkingSet")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool K32EmptyWorkingSet(IntPtr process);
}
