using G3MLib.DataFile;
using G3MStudio.Core.Settings;

namespace G3MStudio.Core.Workspace;

/// <summary>Size and write time of a file: what a save compares to find a file that another program changed.</summary>
internal readonly record struct FileStamp(long Length, DateTime WriteUtc)
{
    public static FileStamp? Of(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? new FileStamp(info.Length, info.LastWriteTimeUtc) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

public sealed partial class Workspace
{
    private FileStamp? _stamp;

    /// <summary>The file as it was when it was read or last written by this workspace; taken before a read, so a change during the read counts as a change.</summary>
    internal void RememberStamp(FileStamp? stamp = null) => _stamp = stamp ?? FileStamp.Of(Path);

    /// <summary>
    /// Asked before a save replaces a file that changed on disk since it was opened or last saved. True overwrites it. Core shows no dialog: the window sets this;
    /// without it such a save is refused.
    /// </summary>
    public Func<Task<bool>>? ConfirmOverwriteChanged { get; set; }

    /// <summary>Asked once before a copy of an archive's data file replaces files beside its target; without an answer it replaces none.</summary>
    public Func<IReadOnlyList<string>, Task<bool>>? ConfirmReplaceFiles { get; set; }

    /// <summary>Another program replaced the file since it was opened or last saved.</summary>
    internal bool ChangedOnDisk => _stamp is { } known && FileStamp.Of(Path) is { } now && now != known;

    private async Task<SaveResult?> RefuseIfChangedOnDiskAsync(SavePipeline pipeline, bool interactive)
    {
        var accept = pipeline.OriginalChanged is { } check ? await check(Archive?.Outer ?? Path) : null;
        var archived = Archive?.OutsideChange();
        if (!ChangedOnDisk && accept is null && archived is null) return null;
        // A save nobody asked for (autosync) never opens a dialog: it is refused and the caller remembers the change.
        if (interactive && ConfirmOverwriteChanged is { } ask && await ask())
        {
            accept?.Invoke();
            Archive?.OutsideChange()?.Invoke(); // asked again: a picked archive counts as what was just accepted
            return null;
        }

        return new SaveResult(false, SaveFailure.ChangedOnDisk, "The file was changed outside G3MStudio since it was opened or saved.");
    }

    /// <summary>The checksum of the file just written. A scanner can hold it for a moment, so a failed read is tried again; null with the error when it keeps failing.</summary>
    private async Task<(DataFileIdentity? Identity, Exception? Error)> ReadIdentityAsync(SavePipeline pipeline)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return (await DataFileIdentity.ComputeAsync(Path, CancellationToken.None), null);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (attempt < pipeline.LockRetries)
                {
                    await Task.Delay(pipeline.LockRetryDelay, CancellationToken.None);
                    continue;
                }

                FailureReport.Report(e, "save-identity", new Dictionary<string, string> { ["g3mlib.version"] = FailureReport.G3MLibVersion });
                return (null, e);
            }
        }
    }

    /// <summary>A save ended: edits run again unless another save, export or background edit still holds them.</summary>
    private void EndSave()
    {
        if (Thaw()) ApplyQueued();
    }

    /// <summary>A background edit that is changing the model finishes first; edits that start later wait for the freeze.</summary>
    private async Task WaitForAppliedEdits()
    {
        await _applying.WaitAsync(CancellationToken.None);
        _applying.Release();
    }

    private readonly Lock _busyGate = new();
    private readonly CancellationTokenSource _closing = new();
    private int _busy;
    private bool _disposeWanted;

    /// <summary>A job that reads the model off the UI thread (save, project write) enters, so closing the file waits for it instead of disposing the model under it.</summary>
    private void Enter()
    {
        lock (_busyGate)
        {
            ObjectDisposedException.ThrowIf(_disposeWanted, this);
            _busy++;
        }
    }

    private void Leave()
    {
        lock (_busyGate)
        {
            if (--_busy > 0 || !_disposeWanted) return;
        }

        Release();
    }

    /// <summary>
    /// Keeps the model for a background job that reads it under <see cref="Lock"/> over a long time (one entry after another): closing the file waits until the result is disposed.
    /// Null once the file is closing.
    /// </summary>
    public IDisposable? Hold()
    {
        try { Enter(); }
        catch (ObjectDisposedException) { return null; }
        return new Held(this);
    }

    private sealed class Held(Workspace workspace) : IDisposable
    {
        private int _left;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _left, 1) == 0) workspace.Leave();
        }
    }

    private CancellationTokenSource BeginSave(CancellationToken cancellationToken)
    {
        Enter();
        return CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closing.Token);
    }

    /// <summary>Saves through the pipeline. Edits wait while it runs; on success the journal starts over from the saved file.</summary>
    public Task<SaveResult> SaveAsync(SavePipeline pipeline, IProgress<GameMakerProgress>? progress = null, CancellationToken cancellationToken = default) => SaveCoreAsync(pipeline, progress, true, cancellationToken);

    /// <summary>A save wrote audio group files: the names of the sounds whose audio it replaced, so a project writes those sounds again from the new files.</summary>
    internal event Action<IReadOnlyList<string>>? ExternalAudioWritten;

    /// <summary>A save nobody asked for (autosync): a file changed on disk is refused without a dialog, with <see cref="SaveFailure.ChangedOnDisk"/>.</summary>
    internal Task<SaveResult> SaveUnattendedAsync(SavePipeline pipeline, CancellationToken cancellationToken = default) => SaveCoreAsync(pipeline, null, false, cancellationToken);

    private async Task<SaveResult> SaveCoreAsync(SavePipeline pipeline, IProgress<GameMakerProgress>? progress, bool interactive, CancellationToken cancellationToken)
    {
        // Asked before anything is frozen, so edits go on while the user decides.
        if (await RefuseIfChangedOnDiskAsync(pipeline, interactive) is { } refused) return refused;
        if (Archive is { } archive && !await Task.Run(archive.CanWrite, cancellationToken))
            return new SaveResult(false, SaveFailure.WriteBack, Localization.Localizer.Current.Format("app.archiveReadOnly", ("name", System.IO.Path.GetFileName(archive.Outer))));
        using var linked = BeginSave(cancellationToken);
        Freeze();
        try
        {
            await WaitForAppliedEdits();
            // Replaced audio group entries are written by this save and by no other step: the files beside the data file are not touched before.
            IReadOnlyList<SidecarWrite> sidecars = [];
            string? problem = null;
            if (_externalAudio is { } planned) sidecars = planned.PlanSave(out problem);
            if (problem is not null) return new SaveResult(false, SaveFailure.ValidationFailed, problem);
            string[] written = [];
            var saved = false;
            SaveResult result;
            try
            {
                if (_externalAudio is { } external && sidecars.Count > 0)
                {
                    written = [.. external.PendingSounds()];
                    external.BeginWrite();
                }

                result = await pipeline.SaveAsync(Data, Path, progress, sidecars, cancellationToken: linked.Token);
                saved = result.Saved || result.Failure == SaveFailure.WriteBack; // the file is replaced; only its picked file has not got it
            }
            finally
            {
                if (_externalAudio is { } external && sidecars.Count > 0) external.EndWrite(saved);
            }

            if (result.BackupFailure is { } backupFailure) ReportDataWriteFailure(backupFailure);
            if (!saved) return result;
            if (sidecars.Count > 0) ExternalAudioWritten?.Invoke(written);

            // No cancellation from here: the file is already replaced, so the journal must follow.
            RememberStamp();
            var (identity, identityError) = await ReadIdentityAsync(pipeline);
            // The file is new all the same: its size follows and the hash is unknown (empty) until it is read again, so the journal never pairs it with the old file.
            Identity = identity ?? Identity with { Size = FileStamp.Of(Path)?.Length ?? Identity.Size, Md5 = "" };
            JournalSuspended = false;
            // The file is saved whatever happens to the files in the data folder: a failure there is a warning, not a failed save.
            try
            {
                _journal?.Reset(Identity, []);
                if (identity is not null) IdentityChanged?.Invoke(identity);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                ReportDataWriteFailure(e);
            }

            if (identityError is not null) result = result with { Warning = identityError.Message };
            // The journal already follows the new file; only then the archive, so a crash on the way loses no edit.
            var delivered = result.Saved && Archive is null;
            try
            {
                if (result.Saved && Archive is { } kept)
                {
                    result = await kept.WriteAsync(pipeline, result);
                    delivered = result.Saved;
                }
            }
            finally
            {
                Unsent = !delivered; // before the mark, so whoever it wakes sees a document that is still changed
                History.MarkSaved();
            }

            return result;
        }
        finally
        {
            try
            {
                EndSave();
            }
            finally
            {
                Leave();
            }
        }
    }

    /// <summary>
    /// Writes the model to another file (Save As, Save a Copy, the run copy). Edits wait while it runs, as for a save, so the file never holds half an edit. While replaced audio group entries wait, the group files go
    /// with it: into another folder under their names, or for a <paramref name="runCopy"/> beside it under throwaway names. Into the folder of the open file that cannot be done without changing the files the open file
    /// uses, so it is refused with <see cref="SaveFailure.GroupAudioPending"/> (nothing is written and nothing is deleted).
    /// </summary>
    public async Task<SaveResult> SaveCopyAsync(SavePipeline pipeline, string target, bool runCopy = false, IProgress<GameMakerProgress>? progress = null, Func<Action?>? changeModel = null, CancellationToken cancellationToken = default)
    {
        // The open file itself is a normal save: identity, journal and the saved mark follow it.
        if (string.Equals(System.IO.Path.GetFullPath(target), Path, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
        {
            // A change meant for a copy only would end up in the real file.
            if (changeModel is not null) throw new ArgumentException("A model change for a copy cannot be saved into the open file.", nameof(changeModel));
            return await SaveAsync(pipeline, progress, cancellationToken);
        }
        using var linked = BeginSave(cancellationToken);
        Freeze();
        try
        {
            await WaitForAppliedEdits();
            IReadOnlyList<SidecarWrite> sidecars = [];
            IReadOnlyDictionary<int, string> renamed = new Dictionary<int, string>();
            if (_externalAudio is { } external)
            {
                sidecars = external.PlanCopy(target, runCopy, out var refused, out renamed, out var problem);
                if (refused) return new SaveResult(false, SaveFailure.GroupAudioPending, "Replaced audio is waiting for a save. Save As into another folder, or save first.");
                if (problem is not null) return new SaveResult(false, SaveFailure.ValidationFailed, problem);
            }

            if (!runCopy && Archive is { } archive)
            {
                var files = await Task.Run(() => archive.CopyChanges(target), linked.Token);
                sidecars = [.. sidecars, .. files.Where(file => !sidecars.Any(side => PathRules.Same(side.Target, file.Target)))];
                string[] replaced = [.. sidecars.Select(side => side.Target).Where(File.Exists)];
                if (replaced.Length > 0 && (ConfirmReplaceFiles is null || !await ConfirmReplaceFiles(replaced))) throw new OperationCanceledException();
                foreach (var side in sidecars) Directory.CreateDirectory(System.IO.Path.GetDirectoryName(side.Target) ?? ".");
            }

            return await pipeline.SaveAsync(Data, target, progress, sidecars, async () =>
            {
                await TemporaryChange.WaitAsync(linked.Token); // a cancel or a close does not wait for a project export
                Action? callerUndo = null;
                var original = new Dictionary<int, string?>();
                void Undo()
                {
                    try
                    {
                        using (Write())
                            foreach (var (group, path) in original) Data.AudioGroups[group].Path.Content = path;
                    }
                    finally
                    {
                        try { callerUndo?.Invoke(); }
                        finally { TemporaryChange.Release(); }
                    }
                }

                try
                {
                    // Off the caller's thread: the write lock waits for every reader, and a window must not stop for that.
                    await Task.Run(() =>
                    {
                        callerUndo = changeModel?.Invoke();
                        using (Write())
                            foreach (var (group, name) in renamed)
                            {
                                original[group] = Data.AudioGroups[group].Path.Content;
                                Data.AudioGroups[group].Path.Content = name; // the same string object: a new one would not be in the string table
                            }
                    }, CancellationToken.None);
                }
                catch
                {
                    await Task.Run(Undo, CancellationToken.None);
                    throw;
                }

                return Undo;
            }, linked.Token);
        }
        finally
        {
            try
            {
                EndSave();
            }
            finally
            {
                Leave();
            }
        }
    }
}
