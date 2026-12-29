using System.Globalization;
using Avalonia.Threading;
using G3MStudio.Core.Notifications;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Workspace;
using G3MStudio.Editor;
using G3MStudio.Localization;

namespace G3MStudio;

/// <summary>The low-memory system: the memory limit from Settings, the governor, what it releases, and the report when an operation still runs out of memory.</summary>
public sealed partial class MainWindow
{
    private int _appliedMemoryMb;
    private StringsWindow? _strings;

    public MemoryGovernor Memory { get; } = new(new GcMemorySource(), marshal: action => Dispatcher.UIThread.Post(action));

    private long _lastInputTick;

    private void InitMemory()
    {
        // Tunnel handlers see the input before any control handles it.
        AddHandler(PointerPressedEvent, (_, _) => _lastInputTick = Environment.TickCount64, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
        AddHandler(KeyDownEvent, (_, _) => _lastInputTick = Environment.TickCount64, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
        // Rebuildable caches go at High. Edits, the undo history and typed code are never touched, and neither are the views of tabs.
        Memory.OnPressure(MemoryLevel.High, () =>
        {
            if (Dispatcher.UIThread.CheckAccess()) ReleaseCaches();
            else Dispatcher.UIThread.Post(ReleaseCaches);
        });
        _ = new LowMemoryNotice(Memory, Notifications, () => Loc.Current["memory.low"]);
        _search.IsLowMemory = () => Memory.IsLow;
        // Parallel work fails once per worker: one message for them all.
        void ranOut() => Dispatcher.UIThread.Post(() =>
        {
            var text = Loc.Current.Format("memory.failed", ("name", Loc.Current["memory.opTask"]));
            if (Notifications.Active.All(n => n.Text != text)) NotifyOutOfMemory("memory.opTask");
        });
        UiTask.RanOutOfMemory += ranOut;
        Closed += (_, _) => UiTask.RanOutOfMemory -= ranOut;
        Memory.LevelChanged += (_, _) => ShowMemory();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            SampleUsageAsync().Forget();
            TrimWhenSettled(Memory.Last.WorkingSetBytes);
            if (MotionGate.Busy || ++_pageTicks % 15 != 0) return;
            PagePixels.ForgetDecoded(); // every 30 seconds
            EncodeIdlePagesAsync(PagePixels.IdleAfter, PagePixels.RawCap).Forget();
        };
        timer.Start();
        void libraryMissing(string file) => Notify(NotificationLevel.Warning, Loc.Current.Format("audio.noLibrary", ("file", file)));
        Audio.AudioDevices.LibraryMissing += libraryMissing;
        // With no tab left open nothing shows the decoded pages (about 100 MB on a big file): free them once the last tab has been closed for a while.
        var idle = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        idle.Tick += (_, _) =>
        {
            idle.Stop();
            if (Docking.Tabs.Tabs.Count != 0) return;
            // Off the UI thread: Relieve trims the collector, which waits for a collection for seconds.
            _ = Task.Run(() =>
            {
                Memory.Relieve();
                ProcessMemory.Reclaim();
            });
        };
        Docking.Changed += () =>
        {
            idle.Stop();
            if (Workspaces.Current is not null && Docking.Tabs.Tabs.Count == 0) idle.Start();
        };
        Closed += (_, _) => idle.Stop();
        Closed += (_, _) =>
        {
            Audio.AudioDevices.LibraryMissing -= libraryMissing;
            timer.Stop();
            Memory.Dispose();
            _layerAutosave?.Dispose();
            Audio.AudioDevices.Shutdown();
            Audio.AudioCaptureDevices.Shutdown();
        };
        Memory.Poll();
        Memory.Start();
        // The start page and the first paint touch pages that are not needed again: give them back once the window has settled.
        DispatcherTimer.RunOnce(() => _ = Task.Run(ProcessMemory.TrimWorkingSet), TimeSpan.FromSeconds(4));
    }

    private long _lastWorkingSet, _floorWorkingSet, _lastTrimTick;
    private bool _justTrimmed;

    /// <summary>
    /// Decoding pages and building tabs leaves hundreds of MB in the working set that nothing touches any more (the native heap keeps its pages). When the working
    /// set has grown by 192 MB over what the program needed after the last trim and has stopped moving, the pages are given back; they come back on demand.
    /// </summary>
    private void TrimWhenSettled(long workingSet)
    {
        if (_justTrimmed)
        {
            (_floorWorkingSet, _justTrimmed) = (workingSet, false);
        }
        // A big file keeps more than 192 MB hot, so without a pause the trim would repeat and every page would fault back in while the user works.
        else if (workingSet > _floorWorkingSet + (192L << 20) && Math.Abs(workingSet - _lastWorkingSet) < (16L << 20) && Environment.TickCount64 - _lastTrimTick > 120_000)
        {
            (_justTrimmed, _lastTrimTick) = (true, Environment.TickCount64);
            _ = Task.Run(ProcessMemory.TrimWorkingSet);
        }

        _lastWorkingSet = workingSet;
    }

    private DispatcherTimer? _reclaim;
    private int _reclaimWaits;

    /// <summary>
    /// After a file closed or another one took its place, the old data is garbage and its bitmaps wait for their finalizers. A second later (the views have let go by
    /// then) one collection gives it back; a closed file also trims the working set. Nothing runs while a file is loading, so the load is never slowed.
    /// </summary>
    private void ReclaimAfterFile()
    {
        _reclaimWaits = 0;
        if (_reclaim is null)
        {
            // A timer of its own, stopped with the window: a one-shot timer would keep a closed window alive until it fires.
            _reclaim = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _reclaim.Tick += (_, _) => ReclaimNow();
            Closed += (_, _) => _reclaim.Stop();
        }

        _reclaim.Stop();
        _reclaim.Start();
    }

    private void ReclaimNow()
    {
        _reclaim?.Stop();
        if (_opening is not null) return;
        // Wait for a pause in the input (a few times at most), so the collection does not land in the middle of typing.
        if (_reclaimWaits++ < 5 && Environment.TickCount64 - _lastInputTick < 1500)
        {
            _reclaim?.Start();
            return;
        }

        var closed = Workspaces.Current is null;
        _ = Task.Run(() => ProcessMemory.Reclaim(closed));
    }

    private bool _releaseWaiting;

    private void ReleaseCaches()
    {
        // Freeing caches is a burst of work on the UI thread: it waits for a running animation to end.
        if (MotionGate.Busy)
        {
            if (_releaseWaiting) return; // one wait is enough, the pressure events that follow join it
            _releaseWaiting = true;
            DispatcherTimer.RunOnce(() => { _releaseWaiting = false; ReleaseCaches(); }, TimeSpan.FromMilliseconds(MotionGate.TailMs));
            return;
        }

        EncodeIdlePagesAsync(TimeSpan.Zero, 0).Forget();
        PagePixels.ForgetDecoded();
        _textures.Trim();
        _thumbs?.Clear();
        _strings?.DropIndex();
        _goToData = default;
        if (Workspaces.Current is not { } workspace) return;
        CodeSearch.Forget(workspace);
        ReferenceCache.Of(workspace.Data).Invalidate();
        workspace.ReleaseDecompileContext();
        LiveCompile.Release(workspace);
    }

    private int _pageTicks;
    private bool _encodingPages;

    /// <summary>
    /// Encodes the texture pages the image editor keeps as raw pixels back to their format when nobody wrote to them for <paramref name="idle"/>, or the oldest
    /// ones while all raw pages pass <paramref name="cap"/> bytes, so a long editing session does not keep growing. The encode runs off the UI thread; the swap
    /// skips a page an edit wrote in the meantime.
    /// </summary>
    private async Task EncodeIdlePagesAsync(TimeSpan idle, long cap)
    {
        if (_encodingPages || Workspaces.Current is not { } workspace) return;
        _encodingPages = true;
        try
        {
            await EncodeIdlePagesAsync(workspace, idle, cap);
        }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException or NotSupportedException)
        {
            if (e is not ObjectDisposedException) FailureReport.Report(e, "pages-encode");
            // The workspace closed or the format cannot be written here: the page stays raw, and the save encodes it as before.
        }
        finally
        {
            _encodingPages = false;
        }
    }

    internal static async Task EncodeIdlePagesAsync(Workspace workspace, TimeSpan idle, long cap)
    {
        // Closing the file waits for the pages in hand instead of releasing the model under them.
        using var held = workspace.Hold();
        if (held is null) return;
        // The read lock too is awaited off the UI thread: a save or a long background edit holds the write lock for many seconds.
        var pages = await Task.Run(() =>
        {
            using (workspace.Lock.Read()) return PagePixels.Idle(workspace.Data, idle, cap);
        });
        foreach (var page in pages)
        {
            var encoded = await Task.Run(() => PagePixels.Encode(page));
            // The write lock is awaited off the UI thread so a long background read cannot freeze the window; the swap keeps the same pixels in another format.
            await Task.Run(() =>
            {
                using (workspace.Write()) PagePixels.PutBack(page, encoded);
            });
        }
    }

    private void ApplyMemoryLimit(int megabytes)
    {
        if (megabytes == _appliedMemoryMb) return;
        _appliedMemoryMb = megabytes;
        Memory.LimitBytes = megabytes * 1048576L;
        if (MemoryLimit.Apply(megabytes) is { } reason) Notify(NotificationLevel.Warning, Loc.Current.Format("memory.limitRefused", ("reason", reason)));
    }

    private ProcessUsage? _previous = ProcessUsage.Now;
    private bool _sampling;
    private long _displayBytes;
    private double _cpu;

    private async Task SampleUsageAsync()
    {
        if (_sampling) return;
        var hidden = WindowState == Avalonia.Controls.WindowState.Minimized;
#if MOBILE
        hidden |= Mobile.Device.Background;
#endif
        if (!MemoryText.IsEffectivelyVisible || hidden)
        {
            _previous = null;
            return;
        }

        _sampling = true;
        try
        {
            var now = ProcessUsage.Now;
            if (_previous is { } previous) _cpu = now.PercentSince(previous, OperatingSystem.IsWindows() ? Environment.ProcessorCount : 1);
            _previous = now;
#if MOBILE
            _displayBytes = await Task.Run(Mobile.Device.MemoryBytes);
#else
            _displayBytes = await Task.Run(ProcessUsage.MemoryBytes);
#endif
            ShowMemory();
        }
        finally
        {
            _sampling = false;
        }
    }

    private void ShowMemory()
    {
        Avalonia.Controls.ToolTip.SetTip(MemoryText, Loc.Current["memory.scope"]);
        var bytes = _displayBytes;
        if (bytes == 0) return;
        var used = bytes >= 1L << 30 ? (bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture) + " GB" : (bytes >> 20) + " MB";
        MemoryText.Text = Loc.Current.Format(Memory.IsLow ? "memory.statusLow" : "memory.status", ("used", used)) + FormattableString.Invariant($"   CPU {_cpu,5:0.0}%");
    }

    /// <summary>Tells the user an operation ran out of memory, after the caches were freed and the operation was tried once more (where it can be).</summary>
    private void NotifyOutOfMemory(string operationKey)
    {
        Memory.Relieve();
        Notify(NotificationLevel.Error, Loc.Current.Format("memory.failed", ("name", Loc.Current[operationKey])));
    }
}
