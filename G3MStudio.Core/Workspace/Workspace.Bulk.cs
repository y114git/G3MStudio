namespace G3MStudio.Core.Workspace;

public sealed partial class Workspace
{
    /// <summary>
    /// Runs a change that cannot be undone (an import) under the write lock and then drops the undo stack, whether the change finished or not.
    /// Normally only on a workspace without unsaved edits, so the journal never has to mix them with a change it cannot replay. With allowUnsaved the owner chose to go on:
    /// the unsaved edits stay in memory but can no longer be undone, and crash recovery starts from this point.
    /// </summary>
    public void ApplyBulk(Action change, bool allowUnsaved = false)
    {
        History.Locks?.CheckBulk();
        if (History.IsDirty && !allowUnsaved) throw new InvalidOperationException("Save or revert the unsaved changes first.");
        using (Write())
        {
            _decompileContext = null;
            try
            {
                change();
            }
            finally
            {
                FillEmptyFrames();
                History.Barrier();
                _journal?.Reset(Identity, []);
                JournalSuspended = true;
            }
        }

        BulkApplied?.Invoke();
    }

    /// <summary>
    /// Like <see cref="ApplyBulk"/>, but the change runs on a pool thread and every event (the history changing, the project refreshing) is raised on the
    /// thread that called this, which a window needs because its controls belong to its own thread.
    /// It waits for a running save or export and holds the edits like a background edit does, so a save never writes a half changed model and a save asked meanwhile waits for it.
    /// The lock order is the workspace freeze, then the model write lock, then the library data gate (taken by the script, patch or import itself, and by the data writer);
    /// nothing takes them in another order, so a save and a bulk change cannot wait for each other.
    /// </summary>
    public async Task ApplyBulkAsync(Action change, bool allowUnsaved = false)
    {
        History.Locks?.CheckBulk();
        if (History.IsDirty && !allowUnsaved) throw new InvalidOperationException("Save or revert the unsaved changes first.");
        while (History.Frozen) await Task.Delay(50);
        Enter();
        Freeze();
        await _applying.WaitAsync(CancellationToken.None);
        try
        {
            await Task.Run(() =>
            {
                using (Write())
                {
                    _decompileContext = null;
                    try
                    {
                        change();
                    }
                    finally
                    {
                        FillEmptyFrames();
                        _journal?.Reset(Identity, []);
                    }
                }
            }, CancellationToken.None);
        }
        finally
        {
            _applying.Release();
            try
            {
                History.Barrier();
                JournalSuspended = true;
                BulkApplied?.Invoke();
            }
            finally
            {
                try
                {
                    // Edits and saves asked while it ran were held; they follow it.
                    if (Thaw()) ApplyQueued();
                }
                finally
                {
                    Leave();
                }
            }
        }
    }

    // A script can leave an empty slot in the frame list of a sprite. The writer skips the slot but counts it, which makes a file nobody can read.
    private void FillEmptyFrames()
    {
        foreach (var frames in (Data.Sprites ?? []).Select(s => s?.Textures).OfType<G3MLib.DataFile.GameMakerSimpleList<G3MLib.DataFile.Models.GameMakerSprite.TextureEntry>>())
            for (var i = 0; i < frames.Count; i++)
                frames[i] ??= new G3MLib.DataFile.Models.GameMakerSprite.TextureEntry();
    }

    /// <summary>A bulk change finished: a project has to refresh every resource.</summary>
    public event Action? BulkApplied;
}
