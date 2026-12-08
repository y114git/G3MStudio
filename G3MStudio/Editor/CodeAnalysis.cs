using Avalonia.Threading;
using G3MLib.DataFile;
using G3MLib.Analyzer.Compiler;
using G3MLib.Modding.Integrity;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Editor;

/// <summary>
/// Settings > Code: every code entry of the open file goes through the live check of a code tab (the compile of the real game, then the code check), so the
/// Problems panel lists the problems of entries nobody opened, and the links of the data file are checked as Tools > Check Data File does.
/// Runs on a few low priority threads, one entry at a time, and keeps no text after an entry is checked.
/// An edit sends the entries it touched through again, and every entry when the names the code can use changed (resources, nicknames, declarations of other entries).
/// A result read from text that an edit changed meanwhile is dropped, so the panel always shows the latest text. An entry open in a code tab is left to its tab.
/// </summary>
public sealed class CodeAnalysis : IDisposable
{
    private readonly Func<string, bool> _openInTab;
    private readonly int _workers;
#pragma warning disable CA2213 // a worker may still read the token after Dispose; the source holds no timer or handle
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _refreshing = new(1, 1);
#pragma warning restore CA2213
    private readonly Lock _gate = new();
    private readonly Queue<string> _queue = new();
    private readonly HashSet<string> _queued = new(StringComparer.Ordinal);
    // How often each entry was touched by an edit, and how often every entry was; a result made before the last touch is out of date.
    private readonly Dictionary<string, int> _touched = new(StringComparer.Ordinal);
    private int _epoch;
    private readonly List<(string Entry, int Touched, int Epoch, IReadOnlyList<GmlDiagnostic>? Found)> _results = [];
    private readonly DispatcherTimer _flush = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly DispatcherTimer _links = new() { Interval = TimeSpan.FromSeconds(1) };
    private TaskCompletionSource _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _running, _done, _total, _stopped;
    private bool _linksRunning, _linksDue;
    private GmlLintContext? _lint;
    private long? _names;

    /// <summary>Called after an entry is decompiled and before its text is checked, so a test can edit the entry in between.</summary>
    internal static Action<Workspace, string>? Decompiled;

    /// <param name="workspace">The open file.</param>
    /// <param name="openInTab">Whether a code tab shows the entry; its problems are then the tab's.</param>
    /// <param name="workers">Threads that check at the same time; 0 for half the processors, at most four.</param>
    public CodeAnalysis(Workspace workspace, Func<string, bool> openInTab, int workers = 0)
    {
        (Workspace, _openInTab) = (workspace, openInTab);
        _workers = workers > 0 ? workers : Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
        _flush.Tick += (_, _) => Flush();
        _links.Tick += (_, _) =>
        {
            _links.Stop();
            CheckLinksAsync().Forget();
        };
        workspace.History.Changed += OnHistoryChanged;
        workspace.Nicknames.Changed += OnNamesChanged;
        GmlProjectSymbols.Ready += OnSymbolsReady;
    }

    public Workspace Workspace { get; }

    private bool Stopped => Volatile.Read(ref _stopped) != 0;

    /// <summary>Entries checked and entries to check in this run; raised on the UI thread.</summary>
    public (int Done, int Total) Progress
    {
        get { lock (_gate) return (_done, _total); }
    }

    public bool IsRunning
    {
        get { lock (_gate) return !Stopped && (_running > 0 || _queue.Count > 0 || _results.Count > 0); }
    }

    public event Action? ProgressChanged;

    /// <summary>Completes when every queued entry is checked and its result is in the Problems panel, or the scan stopped.</summary>
    public Task Idle
    {
        get { lock (_gate) return _idle.Task; }
    }

    /// <summary>Checks the links, then queues every top-level entry once the names other entries declare are known (the code check needs them). Call it on the UI thread.</summary>
    public async Task StartAsync()
    {
        CheckLinksAsync().Forget();
        try
        {
            await GmlProjectSymbols.ReadyAsync(Workspace).WaitAsync(_stop.Token);
            if (await RefreshAsync() is { } read) Enqueue(read.All);
        }
        catch (OperationCanceledException)
        {
            // stopped before it began
        }
    }

    // Raised by the history on the thread of the edit, sometimes under the write lock and sometimes after it (a bulk change); the model is not read here.
    private void OnHistoryChanged()
    {
        var history = Workspace.History;
        if (history.Last is null && !history.IsDirty) return; // a save changes no code
        var touches = history.Last?.Touches;
        string[]? entries = null;
        lock (_gate)
        {
            if (touches is null || touches.Any(t => t.Type == "CodeEntries" && t.Name is null)) _epoch++; // every entry may be different now
            else
            {
                entries = [.. touches.Where(t => t.Type == "CodeEntries").Select(t => t.Name).OfType<string>().Distinct()];
                foreach (var name in entries) _touched[name] = _touched.GetValueOrDefault(name) + 1;
            }
        }

        Dispatcher.UIThread.Post(() =>
        {
            RequeueAsync(entries).Forget();
            ScheduleLinks();
        });
    }

    private void OnNamesChanged() => Dispatcher.UIThread.Post(() => RequeueAsync([]).Forget());

    // A build of the declarations of every entry is done: a changed macro, enum or global changes what the other entries may use.
    private void OnSymbolsReady(Workspace ready)
    {
        if (ReferenceEquals(ready, Workspace)) RequeueAsync([]).Forget();
    }

    // On the UI thread: the context is read again, then the entries are queued; null entries means every entry, and so does a change of the known names.
    private async Task RequeueAsync(string[]? entries)
    {
        try
        {
            if (await RefreshAsync() is not { } read) return;
            if (entries is null || read.NamesChanged) Enqueue(read.All);
            else if (entries.Length > 0) Enqueue(entries);
        }
        catch (OperationCanceledException)
        {
            // stopped
        }
    }

    // Builds the code check context of the open file and lists its entries off the UI thread (it reads the model under the read lock, which a save can hold for seconds).
    // Null once stopped or closed. NamesChanged when the names the code can use differ from the last time.
    private async Task<(string[] All, bool NamesChanged)?> RefreshAsync()
    {
        await _refreshing.WaitAsync(_stop.Token);
        try
        {
            if (Stopped) return null;
            var read = await Task.Run(() =>
            {
                using var held = Workspace.Hold();
                if (held is null) return default((GmlLintContext, long, string[])?);
                var lint = GmlLintSource.For(Workspace);
                string[] entries;
                using (Workspace.Lock.Read()) entries = [.. Workspace.Data.Code.Where(c => c?.ParentEntry is null).Select(c => c?.Name?.Content).OfType<string>()];
                return (lint, NamesHash(), entries);
            }, _stop.Token);
            if (read is not { } got || Stopped) return null;
            var (context, names, all) = got;
            var changed = _names is { } last && last != names;
            if (changed)
                lock (_gate) _epoch++;
            (_lint, _names) = (context, names);
            return (all, changed);
        }
        catch (ObjectDisposedException)
        {
            return null; // the file closed meanwhile
        }
        finally
        {
            _refreshing.Release();
        }
    }

    // The names a check of one entry looks up outside it: resources and their nicknames, and what other entries declare. A sum of hashes, so the order does not matter.
    private long NamesHash()
    {
        long hash = 0;
        foreach (var name in GmlNames.Completions(Workspace)()) hash += StringComparer.Ordinal.GetHashCode(name.Key);
        foreach (var name in GmlProjectSymbols.DeclaredNames(Workspace)) hash += StringComparer.Ordinal.GetHashCode(name) * 31L;
        return hash;
    }

    private void Enqueue(IEnumerable<string> entries)
    {
        var start = 0;
        lock (_gate)
        {
            if (Stopped) return;
            if (_running == 0 && _queue.Count == 0 && _results.Count == 0)
            {
                (_done, _total) = (0, 0); // a new run counts from zero
                if (_idle.Task.IsCompleted) _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            foreach (var entry in entries)
            {
                if (!_queued.Add(entry)) continue;
                _queue.Enqueue(entry);
                _total++;
            }

            // A worker leaves under this lock when it finds the queue empty, so the count of running workers is exact here.
            start = Math.Min(_workers - _running, _queue.Count);
            _running += Math.Max(0, start);
        }

        for (var i = 0; i < start; i++)
            new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Code analysis" }.Start();
        _flush.Start();
        ProgressChanged?.Invoke();
        if (start == 0) CheckIdle();
    }

    private void Work()
    {
        var left = false;
        try
        {
            while (Next() is var (entry, touched, epoch))
            {
                using var held = Workspace.Hold();
                if (held is null) return;
                var found = Check(entry);
                lock (_gate) _results.Add((entry, touched, epoch, found));
            }

            left = true; // Next took this worker off the count
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
        {
            // stopped, or the file closed
        }
        catch (OutOfMemoryException)
        {
            // The check is optional: it stops and gives the memory back rather than fail the window.
            _stop.Cancel();
            Dispatcher.UIThread.Post(Dispose);
        }
        finally
        {
            if (!left)
                lock (_gate) _running--;
            Dispatcher.UIThread.Post(CheckIdle);
        }
    }

    // The next entry; null takes the worker off the count under the same lock an enqueue uses, so a new entry either finds it running or starts another.
    private (string Entry, int Touched, int Epoch)? Next()
    {
        lock (_gate)
        {
            if (Stopped || _queue.Count == 0)
            {
                _running--;
                return null;
            }

            var entry = _queue.Dequeue();
            _queued.Remove(entry);
            return (entry, _touched.GetValueOrDefault(entry), _epoch);
        }
    }

    // The problems of the entry as a code tab shows them; null when the entry is gone, the decompiler gives up on it (the Explorer marks those) or it is too long to check here.
    private IReadOnlyList<GmlDiagnostic>? Check(string entry)
    {
        var token = _stop.Token;
        token.ThrowIfCancellationRequested();
        string text;
        bool gms2;
        try
        {
            using (Workspace.Lock.Read())
            {
                if (Workspace.Data.Code.ByName(entry) is null) return null;
                text = CodeText.Decompile(Workspace.Data, entry, Workspace.DecompileContext());
                gms2 = Workspace.Gms2OrLater;
            }
        }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException or ObjectDisposedException))
        {
            return null;
        }

        Decompiled?.Invoke(Workspace, entry);
        if (text.Length > EditorOptions.LiveCheckMaxChars) return null; // checked on Apply, as in a tab
        try
        {
            var found = LiveCheck.Compile(Workspace, entry, text, token);
            if (found.Any(d => d.Severity == DiagnosticSeverity.Error) || _lint is not { } lint) return found;
            return [.. found, .. LiveCheck.Lint(text, gms2, GmlLintSource.For(Workspace, entry, lint), token).Select(i => i.Diagnostic)];
        }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException or ObjectDisposedException))
        {
            return null; // a parser failure on odd text: this entry shows nothing, as in a tab
        }
    }

    // On the UI thread: puts the results that still match their text into the Problems panel at once.
    private void Flush()
    {
        List<(string Entry, int Touched, int Epoch, IReadOnlyList<GmlDiagnostic>? Found)> ready;
        lock (_gate)
        {
            ready = [.. _results];
            _results.Clear();
        }

        if (Stopped || Workspace.IsClosed) return;
        if (ready.Count > 0)
        {
            var current = new List<(string, IReadOnlyList<GmlDiagnostic>)>(ready.Count);
            lock (_gate)
                foreach (var (entry, touched, epoch, found) in ready)
                {
                    _done++;
                    // An edit after the read queued the entry again; the newer run shows its result. An entry with nothing to check loses the rows of its older text.
                    if (touched == _touched.GetValueOrDefault(entry) && epoch == _epoch && !_openInTab(entry)) current.Add((entry, found ?? []));
                }

            Workspace.Problems.SetMany(current);
            ProgressChanged?.Invoke();
        }

        CheckIdle();
    }

    private void CheckIdle()
    {
        if (Stopped) return;
        bool idle;
        lock (_gate) idle = _running == 0 && _queue.Count == 0;
        if (!idle) return;
        lock (_gate) idle = _results.Count == 0;
        if (!idle)
        {
            Flush();
            return;
        }

        _flush.Stop();
        // The compile context of the check is as large as the game's variable and function lists; a tab builds it again when it needs it.
        if (!Workspace.IsClosed) LiveCompile.Release(Workspace);
        TaskCompletionSource done;
        lock (_gate) done = _idle;
        if (done.TrySetResult()) ProgressChanged?.Invoke();
    }

    // The links are checked again a second after the last edit, and never twice at the same time.
    private void ScheduleLinks()
    {
        if (Stopped) return;
        _links.Stop();
        _links.Start();
    }

    private async Task CheckLinksAsync()
    {
        if (Stopped) return;
        if (_linksRunning)
        {
            _linksDue = true;
            return;
        }

        _linksRunning = true;
        try
        {
            var (version, issues) = await Workspace.ReadInBackground(data => (Workspace.History.Version, DataIntegrityService.ValidateOnly(data).Issues), _stop.Token);
            if (Stopped || Workspace.IsClosed) return;
            // An edit after the read made these rows old; the check runs again for the new state.
            if (version != Workspace.History.Version) _linksDue = true;
            else Workspace.Problems.SetRaw(IntegrityProblems.Key, IntegrityProblems.From(issues));
        }
        catch (OperationCanceledException)
        {
            // stopped, or the file closed
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            FailureReport.Report(e, "analysis.links", FailureReport.FileTags(Workspace.Path, Workspace.Data));
        }
        finally
        {
            _linksRunning = false;
            if (_linksDue && !Stopped)
            {
                _linksDue = false;
                ScheduleLinks();
            }
        }
    }

    /// <summary>Stops the check: the entry being checked finishes, nothing more is shown. What the panel already lists stays. Call it on the UI thread; a second call does nothing.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
        _stop.Cancel();
        _flush.Stop();
        _links.Stop();
        Workspace.History.Changed -= OnHistoryChanged;
        Workspace.Nicknames.Changed -= OnNamesChanged;
        GmlProjectSymbols.Ready -= OnSymbolsReady;
        TaskCompletionSource idle;
        lock (_gate)
        {
            _queue.Clear();
            _queued.Clear();
            _results.Clear();
            idle = _idle;
        }

        idle.TrySetResult();
        ProgressChanged?.Invoke();
    }
}
