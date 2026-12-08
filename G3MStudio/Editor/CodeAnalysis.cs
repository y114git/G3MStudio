using Avalonia.Threading;
using G3MLib.DataFile;
using G3MLib.Analyzer.Compiler;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Editor;

/// <summary>
/// Settings > Code: every code entry of the open file goes through the live check of a code tab (the compile of the real game, then the code check), so the
/// Problems panel lists the problems of entries nobody opened. Runs on a few low priority threads, one entry at a time, and keeps no text after an entry is checked.
/// An edit sends the entries it touched through again; a result read from text that an edit changed meanwhile is dropped, so the panel always shows the latest text.
/// An entry open in a code tab is left to its tab, which checks what is typed.
/// </summary>
public sealed class CodeAnalysis : IDisposable
{
    private readonly Func<string, bool> _openInTab;
    private readonly int _workers;
#pragma warning disable CA2213 // a worker may still read the token after Dispose; the source holds no timer or handle
    private readonly CancellationTokenSource _stop = new();
#pragma warning restore CA2213
    private readonly Lock _gate = new();
    private readonly Queue<string> _queue = new();
    private readonly HashSet<string> _queued = new(StringComparer.Ordinal);
    // How often each entry was touched by an edit; a result made before the last touch is out of date.
    private readonly Dictionary<string, int> _touched = new(StringComparer.Ordinal);
    private readonly List<(string Entry, int Touched, IReadOnlyList<GmlDiagnostic>? Found)> _results = [];
    private readonly DispatcherTimer _flush = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private TaskCompletionSource _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _running, _done, _total;
    private GmlLintContext? _lint;
    private bool _lintStale = true;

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
        workspace.History.Changed += OnHistoryChanged;
    }

    public Workspace Workspace { get; }

    /// <summary>Entries checked and entries to check in this run; raised on the UI thread.</summary>
    public (int Done, int Total) Progress
    {
        get { lock (_gate) return (_done, _total); }
    }

    public bool IsRunning
    {
        get { lock (_gate) return _running > 0 || _queue.Count > 0 || _results.Count > 0; }
    }

    public event Action? ProgressChanged;

    /// <summary>Completes when every queued entry is checked and its result is in the Problems panel, or the scan stopped.</summary>
    public Task Idle
    {
        get { lock (_gate) return _idle.Task; }
    }

    /// <summary>Queues every top-level entry once the names other entries declare are known (the code check needs them). Call it on the UI thread.</summary>
    public async Task StartAsync()
    {
        try
        {
            await GmlProjectSymbols.ReadyAsync(Workspace).WaitAsync(_stop.Token);
            string[] entries;
            using (var held = Workspace.Hold())
            {
                if (held is null) return;
                entries = await Task.Run(() =>
                {
                    using (Workspace.Lock.Read()) return (string[])[.. Workspace.Data.Code.Where(c => c?.ParentEntry is null).Select(c => c?.Name?.Content).OfType<string>()];
                }, _stop.Token);
            }

            Enqueue(entries);
        }
        catch (OperationCanceledException)
        {
            // stopped before it began
        }
        catch (ObjectDisposedException) when (Workspace.IsClosed)
        {
            // the file closed meanwhile
        }
    }

    private void OnHistoryChanged()
    {
        var history = Workspace.History;
        if (history.Last is null && !history.IsDirty) return; // a save changes no code
        _lintStale = true;
        var touches = history.Last?.Touches;
        string[] entries;
        if (touches is null || touches.Any(t => t.Type == "CodeEntries" && t.Name is null))
        {
            // Changed is raised under the write lock, so the model can be read here without taking the lock again.
            entries = [.. Workspace.Data.Code.Where(c => c?.ParentEntry is null).Select(c => c?.Name?.Content).OfType<string>()];
            lock (_gate)
            {
                // Every entry may be different now: the ones already checked and the ones still waiting go through again.
                foreach (var name in _touched.Keys.ToList()) _touched[name]++;
                foreach (var name in entries) _touched[name] = _touched.GetValueOrDefault(name) + 1;
            }
        }
        else
        {
            entries = [.. touches.Where(t => t.Type == "CodeEntries").Select(t => t.Name).OfType<string>().Distinct()];
            lock (_gate)
                foreach (var name in entries) _touched[name] = _touched.GetValueOrDefault(name) + 1;
        }

        // Queued after the edit lets go of the model: the code check context is read under the read lock.
        if (entries.Length > 0) Dispatcher.UIThread.Post(() => Enqueue(entries));
    }

    private void Enqueue(IEnumerable<string> entries)
    {
        var start = 0;
        lock (_gate)
        {
            if (_stop.IsCancellationRequested) return;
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

            start = Math.Min(_workers - _running, _queue.Count);
            _running += Math.Max(0, start);
        }

        if (_lintStale) RefreshLint();
        for (var i = 0; i < start; i++)
            new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Code analysis" }.Start();
        _flush.Start();
        ProgressChanged?.Invoke();
        if (start == 0) CheckIdle();
    }

    // On the UI thread: the context of the open file is built there, and it reads the model under the read lock, which the write lock of an edit holds while Changed runs.
    private void RefreshLint()
    {
        try
        {
            _lint = GmlLintSource.For(Workspace);
            _lintStale = false;
        }
        catch (ObjectDisposedException)
        {
            // closed meanwhile; the workers stop on their own
        }
    }

    private void Work()
    {
        try
        {
            while (Next() is var (entry, touched))
            {
                using var held = Workspace.Hold();
                if (held is null) return;
                var found = Check(entry);
                lock (_gate) _results.Add((entry, touched, found));
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
        {
            // stopped, or the file closed
        }
        catch (OutOfMemoryException)
        {
            _stop.Cancel(); // the scan is optional: it gives the memory back rather than fail the window
        }
        finally
        {
            lock (_gate) _running--;
            Dispatcher.UIThread.Post(CheckIdle);
        }
    }

    private (string Entry, int Touched)? Next()
    {
        lock (_gate)
        {
            if (_stop.IsCancellationRequested || _queue.Count == 0) return null;
            var entry = _queue.Dequeue();
            _queued.Remove(entry);
            return (entry, _touched.GetValueOrDefault(entry));
        }
    }

    // The problems of the entry as a code tab shows them; null when the entry is gone or the decompiler gives up on it (the Explorer marks those).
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
        List<(string Entry, int Touched, IReadOnlyList<GmlDiagnostic>? Found)> ready;
        lock (_gate)
        {
            ready = [.. _results];
            _results.Clear();
        }

        if (_stop.IsCancellationRequested || Workspace.IsClosed) return;
        if (ready.Count > 0)
        {
            var current = new List<(string, IReadOnlyList<GmlDiagnostic>)>(ready.Count);
            lock (_gate)
                foreach (var (entry, touched, found) in ready)
                {
                    _done++;
                    // An edit after the read queued the entry again; the newer run shows its result.
                    if (found is not null && touched == _touched.GetValueOrDefault(entry) && !_openInTab(entry)) current.Add((entry, found));
                }

            Workspace.Problems.SetMany(current);
            ProgressChanged?.Invoke();
        }

        CheckIdle();
    }

    private void CheckIdle()
    {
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

    /// <summary>Stops the scan: the entry being checked finishes, nothing more is shown. What the panel already lists stays.</summary>
    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        _flush.Stop();
        Workspace.History.Changed -= OnHistoryChanged;
        lock (_gate)
        {
            _queue.Clear();
            _queued.Clear();
            _results.Clear();
            _idle.TrySetResult();
        }

        ProgressChanged?.Invoke();
    }
}
