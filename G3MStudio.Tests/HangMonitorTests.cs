using Avalonia.Threading;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Tests;

public sealed class HangMonitorTests
{
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void BlockTheUiThread(int milliseconds) => Thread.Sleep(milliseconds);

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void BlockTheUiThread(HangMonitor monitor, TimeSpan limit)
    {
        // Held until the report exists: a fixed sleep can end before a slow machine has read the stack, and the thread then looks busy.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (monitor.LastFile is null && clock.Elapsed < limit) Thread.Sleep(50);
    }

    // The monitor appends to the report when the thread answers again, so the file may be open for writing while it is read.
    private static async Task<string> ReadWhileWritten(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }

    [Fact]
    public async Task AUiThreadThatStopsAnsweringIsWrittenDownWithWhatItWasDoing()
    {
        using var dir = new TempDir();
        var sent = new List<string>();
        await HeadlessApp.Run(async () =>
        {
            var deadline = TimeSpan.FromSeconds(60 * Budget.Slowdown); // a loaded machine answers its beats late and reads the stack slowly: wait by the clock, not by loop count
            using var monitor = new HangMonitor(new UserData(dir.File("user")), TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(50), (message, _) => sent.Add(message)) { StackLimit = deadline };
            for (var i = 0; i < 4; i++) { await Task.Delay(50); Dispatcher.UIThread.RunJobs(); } // the first beats are answered
            Assert.Null(monitor.LastFile);
            HangMonitor.Note("open tab probe");
            BlockTheUiThread(monitor, deadline);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (monitor.LastFile is null && clock.Elapsed < deadline) { await Task.Delay(50); Dispatcher.UIThread.RunJobs(); }
            Assert.NotNull(monitor.LastFile);
            var text = await ReadWhileWritten(monitor.LastFile);
            Assert.Contains("did not answer", text, StringComparison.Ordinal);
            // Only Windows can identify the thread, so elsewhere the report says it could not and still holds the rest.
            if (OperatingSystem.IsWindows())
            {
                Assert.Contains("waiting", text, StringComparison.Ordinal); // a sleeping thread uses no processor time
                Assert.Contains(nameof(BlockTheUiThread), text, StringComparison.Ordinal); // the stack names the call that blocks
                Assert.Contains("Application frames, innermost first", text, StringComparison.Ordinal);
            }
            else Assert.Contains("the thread could not be identified", text, StringComparison.Ordinal);
            Assert.Contains("Processor time in that window", text, StringComparison.Ordinal);
            Assert.Contains("Recent actions:", text, StringComparison.Ordinal);
            Assert.Contains("open tab probe", text, StringComparison.Ordinal);
            clock.Restart();
            while (clock.Elapsed < deadline && !(await ReadWhileWritten(monitor.LastFile)).Contains("answered again", StringComparison.Ordinal)) { await Task.Delay(50); Dispatcher.UIThread.RunJobs(); }
            Assert.Contains("answered again", await ReadWhileWritten(monitor.LastFile), StringComparison.Ordinal);
        });

        Assert.Single(sent);
    }

    [Fact]
    public async Task AUiThreadThatKeepsAnsweringWritesNothing()
    {
        using var dir = new TempDir();
        await HeadlessApp.Run(async () =>
        {
            var sent = new List<string>();
            using var monitor = new HangMonitor(new UserData(dir.File("user")), TimeSpan.FromSeconds(4), TimeSpan.FromMilliseconds(50), (message, _) => sent.Add(message));
            for (var i = 0; i < 30; i++) { await Task.Delay(50); Dispatcher.UIThread.RunJobs(); }
            Assert.Null(monitor.LastFile);
            Assert.Empty(sent);
        });
    }

    [Fact]
    public async Task AShortStallIsASlowEventAndNotAHang()
    {
        using var dir = new TempDir();
        var hangs = new List<string>();
        var slow = new List<(TimeSpan Length, string After)>();
        await HeadlessApp.Run(async () =>
        {
            using var monitor = new HangMonitor(new UserData(dir.File("user")), TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(20), (message, _) => hangs.Add(message))
            {
                SlowLimit = TimeSpan.FromMilliseconds(150),
                SlowEvery = TimeSpan.Zero,
                SlowSend = (length, after) => { lock (slow) slow.Add((length, after)); },
            };
            for (var i = 0; i < 4; i++) { await Task.Delay(50); Dispatcher.UIThread.RunJobs(); }
            HangMonitor.Note("tab.open");
            BlockTheUiThread(600);
            var wait = (int)(200 * Budget.Slowdown);
            for (var i = 0; i < wait && slow.Count == 0; i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
        });

        Assert.NotEmpty(slow);
        Assert.True(slow[0].Length >= TimeSpan.FromMilliseconds(150));
        Assert.Equal("tab.open", slow[0].After);
        Assert.Empty(hangs);
    }
}
