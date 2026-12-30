using G3MLib.DataFile;
using G3MLib.DataFile.Decompiler;

namespace G3MStudio.Core.Workspace;

public sealed partial class Workspace
{
    private readonly List<EditCommand> _queued = [];
    private readonly Lock _freezeGate = new();
    private int _freezes;
    // Held while a background edit or probe changes the model, so a save never serializes a half applied edit.
    private readonly SemaphoreSlim _applying = new(1, 1);
    // Held while a copy save has the model changed for the copy only, so a project export never reads that state.
    internal SemaphoreSlim TemporaryChange { get; } = new(1, 1);

    /// <summary>One freeze per save, export, background edit or probe: the history thaws only when the last holder is done.</summary>
    internal void Freeze()
    {
        lock (_freezeGate)
        {
            _freezes++;
            History.Frozen = true;
        }
    }

    /// <summary>True when this was the last holder and the queued edits may run.</summary>
    private bool Thaw()
    {
        lock (_freezeGate)
        {
            if (--_freezes > 0) return false;
            History.Frozen = false;
            return true;
        }
    }

    /// <summary>A queued edit could not be applied when its turn came.</summary>
    public event Action<EditCommand, Exception>? QueuedEditFailed;

    /// <summary>Edits made from now on wait (Project export, save) and run in order when <see cref="ReleaseEdits"/> is called.</summary>
    internal void HoldEdits()
    {
        Enter();
        Freeze();
    }

    internal void ReleaseEdits()
    {
        try
        {
            if (Thaw()) ApplyQueued();
        }
        finally
        {
            Leave();
        }
    }

    /// <summary>Ends a freeze of <paramref name="from"/> and runs the edits that waited in it here: in the same workspace, or in the one that replaced it.</summary>
    internal bool TakeQueued(Workspace from)
    {
        if (from == this) return !Thaw() || ApplyQueued();

        _queued.AddRange(from._queued.Select(c => EditCommand.Create(c.Kind, c.Args.ToDictionary())));
        from._queued.Clear();
        from.Thaw(); // jobs waiting for it go on, and end because it is closed
        return ApplyQueued();
    }

    private bool ApplyQueued()
    {
        var applied = true;
        var queued = _queued.ToList();
        _queued.Clear();
        foreach (var command in queued)
        {
            try
            {
                Change(() =>
                {
                    if (!command.KeepsDecompileContext) _decompileContext = null;
                    History.Execute(command);
                });
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                applied = false;
                QueuedEditFailed?.Invoke(command, e);
            }
        }
        return applied;
    }

    /// <summary>The write lock of the model. An index build in <see cref="PrepareReferences"/> makes way for it, so an edit does not wait for the build to end.</summary>
    public IDisposable Write()
    {
        ReferenceCache.Of(Data).Interrupt();
        return Lock.Write();
    }

    /// <summary>
    /// Builds the reference index off the UI thread before a read that needs it (takes the read lock itself). An edit made meanwhile goes first, and the build starts over after it.
    /// </summary>
    public void PrepareReferences(CancellationToken cancellationToken = default)
    {
        var references = ReferenceCache.Of(Data);
        while (!references.IsBuilt)
        {
            using (Lock.Read())
            {
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, references.NextEdit);
                try
                {
                    references.Get(Data, stop.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    // An edit is waiting for the lock.
                }
            }
        }
    }

    private int _changing; // the managed id of the thread that is changing the model now, 0 when none is

    // The events of the history run inside the lock, so what they set off on this thread must be able to tell that a change is under way.
    private void Change(Action change)
    {
        using (Write())
        {
            _changing = Environment.CurrentManagedThreadId;
            try { change(); }
            finally { _changing = 0; }
        }
    }

    /// <summary>
    /// The way UI code makes an edit: under the model write lock, so background readers (decompiling) never see it half done.
    /// False when the edit was queued because the workspace is saving or exporting, or dropped because another change set it off: an undo takes a view away,
    /// its text box loses the focus and commits the text the undo just replaced.
    /// </summary>
    public bool Edit(EditCommand command)
    {
        if (_changing == Environment.CurrentManagedThreadId) return false;
        if (History.Frozen)
        {
            _queued.Add(command);
            return false;
        }

        Change(() =>
        {
            if (!command.KeepsDecompileContext) _decompileContext = null;
            History.Execute(command);
        });
        return true;
    }

    /// <summary>Reads the model off the UI thread under the read lock; closing the file waits for the read instead of releasing the model under it.</summary>
    /// <exception cref="OperationCanceledException">Cancelled, or the file is already closing.</exception>
    public async Task<T> ReadInBackground<T>(Func<GameMakerData, T> read, CancellationToken cancellationToken)
    {
        try { Enter(); }
        catch (ObjectDisposedException e) { throw new OperationCanceledException("The file is closing.", e); }
        try
        {
            return await Task.Run(() =>
            {
                using (Lock.Read()) return read(Data);
            }, cancellationToken);
        }
        finally
        {
            Leave();
        }
    }

    /// <summary>
    /// Like <see cref="Edit"/> for a long edit: it applies on a pool thread under the write lock, and the history, the journal and the events follow
    /// on the thread that called this. While the workspace is saving or exporting it waits for that to end, then goes first (it is not put in the edit queue, which could not be cancelled).
    /// </summary>
    public async Task EditInBackground(EditCommand command)
    {
        History.Locks?.Check(command);
        while (History.Frozen) await Task.Delay(50);
        Enter(); // closing the file waits for this job; throws before anything is frozen when the file is already closing
        Freeze();
        try
        {
            await _applying.WaitAsync(CancellationToken.None);
            try
            {
                await Task.Run(() =>
                {
                    using (Write())
                    {
                        _decompileContext = null;
                        command.Apply(Data);
                    }
                }, CancellationToken.None);

                Change(() => History.Commit(command));
            }
            finally
            {
                _applying.Release();
            }
        }
        finally
        {
            try
            {
                // Edits made while this one ran were queued; they follow it in the history.
                if (Thaw()) ApplyQueued();
            }
            finally
            {
                Leave();
            }
        }
    }

    /// <summary>
    /// Tries each edit alone and puts the model back after every one, in one pass under the write lock. Returns the edits that threw, with the exception,
    /// so a caller can leave those out before it writes the rest as one group. Nothing is added to the history.
    /// </summary>
    public async Task<IReadOnlyList<(EditCommand Command, InvalidOperationException Error)>> ProbeInBackground(IReadOnlyList<EditCommand> commands)
    {
        while (History.Frozen) await Task.Delay(50);
        Enter();
        Freeze();
        await _applying.WaitAsync(CancellationToken.None);
        try
        {
            return await Task.Run(() =>
            {
                var failures = new List<(EditCommand, InvalidOperationException)>();
                using (Write())
                {
                    _decompileContext = null;
                    foreach (var command in commands)
                    {
                        // An apply that throws leaves the model as before (see EditHistory.Execute); only a revert that throws can leave it changed, and that is reported too.
                        try
                        {
                            command.Apply(Data);
                        }
                        catch (Exception e) when (e is not OutOfMemoryException)
                        {
                            failures.Add((command, Failure(e)));
                            continue;
                        }

                        try
                        {
                            command.Revert(Data);
                        }
                        catch (Exception e) when (e is not OutOfMemoryException)
                        {
                            failures.Add((command, Failure(e)));
                        }
                    }

                    _decompileContext = null;
                }

                return (IReadOnlyList<(EditCommand, InvalidOperationException)>)failures;
            }, CancellationToken.None);
        }
        finally
        {
            _applying.Release();
            try
            {
                if (Thaw()) ApplyQueued();
            }
            finally
            {
                Leave();
            }
        }
    }

    private static InvalidOperationException Failure(Exception e) => e as InvalidOperationException ?? new InvalidOperationException(e.Message, e);

    /// <summary>Counts decompiler setting changes, which are not edits but alter the text of every code entry.</summary>
    public int DecompilerRevision { get; private set; }

    /// <summary>Raised after a decompiler setting changed, so the code on screen can be made again.</summary>
    public event Action? DecompilerSettingsChanged;

    public void DecompilerChanged()
    {
        DecompilerRevision++;
        DecompilerSettingsChanged?.Invoke();
    }

    private GlobalDecompileContext? _decompileContext;
    private readonly Lock _contextLock = new();

    /// <summary>
    /// The context decompiling needs, made once and shared until the next edit: building it reads every function and variable, which costs
    /// far more than decompiling one entry. Call with <see cref="Lock"/> held for reading.
    /// </summary>
    public GlobalDecompileContext DecompileContext()
    {
        lock (_contextLock) return _decompileContext ??= new GlobalDecompileContext(Data);
    }

    /// <summary>Drops the shared decompile context to free memory; the next decompile builds it again.</summary>
    public void ReleaseDecompileContext()
    {
        lock (_contextLock) _decompileContext = null;
    }

    public void Undo()
    {
        Change(() =>
        {
            // Nothing left to undo is not an error: a held key or an editor that counted its own steps can ask once too often.
            if (!History.CanUndo) return;
            _decompileContext = null;
            History.Undo();
        });
    }

    public void Redo()
    {
        Change(() =>
        {
            if (!History.CanRedo) return; // as for undo
            _decompileContext = null;
            History.Redo();
        });
    }

    /// <summary>Undo or redo to any point of the history list.</summary>
    public void MoveTo(int position)
    {
        Change(() =>
        {
            _decompileContext = null;
            History.MoveTo(position);
        });
    }
}
