using G3MLib.DataFile;
using G3MLib.DataFile.Project;
using G3MLib.Modding.Resources;
using G3MStudio.Core.Workspace;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Localization;

namespace G3MStudio.Core.Projects;

/// <summary>
/// The project of one open data file. It writes changed resources into the project folder (autosave), syncs the
/// data file (autosync, Sync, Save) and takes a snapshot on every sync. Both writes read the model on a worker thread under the model
/// read lock while edits wait in the workspace queue.
/// </summary>
public sealed partial class ProjectLink
{
    private readonly Workspace.Workspace _workspace;
    private readonly ProjectRegistry _registry;
    private readonly UserData _userData;
    private readonly SettingsStore _appSettings;
    private readonly HashSet<(string Type, string? Name)> _touched = [];

    private bool _full, _syncing, _reading;
    private DateTimeOffset? _lastChange;
    private DateTimeOffset? _lastSyncStart;

    internal ProjectLink(Workspace.Workspace workspace, ProjectRecord record, ProjectRegistry registry, UserData userData, bool dataFileChanged, SettingsStore appSettings)
    {
        _workspace = workspace;
        Record = record;
        _registry = registry;
        _userData = userData;
        _appSettings = appSettings;
        DataFileChanged = dataFileChanged;
        // A crash may have left the project behind the model (recovered edits) or half written.
        // One attached to a file with unsaved edits, such as a project closed and opened again, has not seen them either.
        _full = workspace.RecoveredEdits > 0 || record.Writing || workspace.History.IsDirty && File.Exists(record.ProjectFile);
        if (workspace.Unsent) _lastChange = DateTimeOffset.Now;
        if (IsUtmt) LoadUtmt();
        workspace.History.Recorded += OnRecorded;
        workspace.BulkApplied += OnBulkApplied;
        workspace.ExternalAudioWritten += OnExternalAudioWritten;
        workspace.History.Changed += OnHistoryChanged;
    }

    /// <summary>The workspace goes on without the project: nothing it does is followed any more.</summary>
    internal void Detach()
    {
        _workspace.History.Recorded -= OnRecorded;
        _workspace.BulkApplied -= OnBulkApplied;
        _workspace.ExternalAudioWritten -= OnExternalAudioWritten;
        _workspace.History.Changed -= OnHistoryChanged;
    }

    private void OnHistoryChanged() => Changed?.Invoke();

    public ProjectRecord Record { get; private set; }

    // A build of an open file is not a sync until the replacement holds the queued edits too.
    internal ProjectRecord? Rebuilt { get; private set; }

    internal async Task FinishRewriteAsync(ProjectRecord record, bool applied)
    {
        if (record.Id != Record.Id) throw new OperationCanceledException();
        if (!applied || record.Synced != _workspace.Identity)
        {
            DataFileChanged = true;
            Changed?.Invoke();
            throw new IOException(G3MStudio.Core.Localization.Localizer.Current["utmtText.pending"]);
        }
        if (IsUtmt) _registry.TakeOver(record);
        else
        {
            await Task.Run(() => RecordSync("merge"));
            _registry.Put(record);
        }
        Record = record;
        DataFileChanged = false;
        Changed?.Invoke();
    }

    public string Folder => Record.Folder;

    public string ProjectFile => Record.ProjectFile;

    public bool IsUtmt => Record.Kind == ProjectKind.Utmt;

    public ProjectSettings Settings => Record.Settings;

    /// <summary>The data file differs from the one the project was last synced with (patched by another tool, game update).</summary>
    public bool DataFileChanged { get => field || IsUtmt && !_syncing && _workspace.ChangedOnDisk; private set; }

    /// <summary>An export or sync is running; edits wait.</summary>
    public bool IsBusy { get; private set; }

    /// <summary>Edits that are not in the data file yet.</summary>
    public int NotSynced => Math.Max(_workspace.Unsent ? 1 : 0, _workspace.History.UnsavedCount);

    /// <summary>Changes that are not in the project folder yet.</summary>
    public bool HasPendingWrite => _full || _touched.Count > 0 || HasMarkedWrite;

    public ProjectState State =>
        _syncing ? ProjectState.Syncing : IsBusy ? ProjectState.Exporting : DataFileChanged ? ProjectState.DataFileChanged : NotSynced > 0 ? ProjectState.NotSynced : ProjectState.Synced;

    public event Action? Changed;

    public SnapshotStore Snapshots
    {
        get
        {
            Record.RequireStudio();
            return new(_userData.Combine("projects", Record.Id));
        }
    }

    private void OnBulkApplied()
    {
        _full = true;
        _sourcesStale = true;
        if (IsUtmt) _unsupported = _unsupported.Add(new("Data", "")); // a script or patch may have changed anything
        _lastChange = DateTimeOffset.Now;
    }

    // The project reads a sound's audio from its group file, which only the save replaces: the sounds are written again once the file holds the new audio.
    private void OnExternalAudioWritten(IReadOnlyList<string> sounds)
    {
        foreach (var sound in sounds) _touched.Add(("Sounds", sound));
        _lastChange = DateTimeOffset.Now;
    }

    private void OnRecorded(string op, EditCommand command)
    {
        if (command.Touches is { } touches)
            foreach (var touch in touches) _touched.Add((touch.Type, touch.Name));
        else
            _full = true;
        if (IsUtmt) RecordUtmt(op, command);
        if (command.ListedInstances is { Room.Name.Content: { } room }) _touched.Add(("Rooms", room));
        _lastChange = DateTimeOffset.Now;
    }

    /// <summary>Problems the library reported while writing the project (a resource that could not be exported is left out).</summary>
    public List<string> Warnings { get; } = [];

    /// <summary>The first export of a new project: every resource, in the background, with progress and cancel.</summary>
    internal async Task ExportAllAsync(IProgress<BatchProgress>? progress, CancellationToken cancellationToken) =>
        await Exclusive(() =>
        {
            SetWriting(true);
            var result = G3MProjectService.Export(_workspace.Data, Folder, _workspace.Path, new G3MProjectOptions { Name = Record.Name }, progress, cancellationToken);
            Warnings.AddRange(result.Warnings);
            SetWriting(false);
            SaveBase();
            ProcessMemory.Reclaim(blocking: true); // what the export decoded and encoded is garbage now; the next phase starts from the size of the data
            return 0;
        }, cancellationToken, repeatable: true);

    /// <summary>Autosave: writes the resources changed since the last write. Returns how many resources were written.</summary>
    public async Task<int> SaveToProjectAsync(CancellationToken cancellationToken = default)
    {
        if (IsUtmt)
        {
            var published = HasPendingWrite ? await Exclusive(() => PublishUtmt(null, cancellationToken), cancellationToken, repeatable: true) : 0;
            _outOfMemory = false;
            return published;
        }

        if (!HasPendingWrite) return 0;
        var full = _full;
        var touches = _touched.ToList();
        _full = false;
        _touched.Clear();
        try
        {
            // Reading the original takes a while before the write holds the project: a sync started meanwhile would write the data file ahead of the project.
            _reading = true;
            OriginalData? original;
            try
            {
                original = await OriginalForAsync(full, cancellationToken);
            }
            finally
            {
                _reading = false;
            }

            using (original)
            {
                var count = await Exclusive(() =>
                {
                    var written = WriteChanges(full, touches, original, cancellationToken);
                    // shortcut: stamped after the write, so a change made outside during the write itself waits for the next one; record per-file hashes if that shows up.
                    Know(DateTime.UtcNow);
                    return written;
                }, cancellationToken, repeatable: true);
                _outOfMemory = false;
                return count;
            }
        }
        catch (OperationCanceledException)
        {
            // The library leaves the folder as it was, so the same changes are written next time.
            _full |= full;
            _touched.UnionWith(touches);
            throw;
        }
        catch
        {
            // Unknown state: the next write redoes everything.
            _full = true;
            throw;
        }
    }

    private int WriteChanges(bool full, List<(string Type, string? Name)> touches, OriginalData? original, CancellationToken cancellationToken)
    {
        SetWriting(true);
        var result = IsDelta ? WriteDelta(full, touches, original, cancellationToken)
            : full
            ? G3MProjectService.Export(_workspace.Data, Folder, _workspace.Path, new G3MProjectOptions { Name = Record.Name }, null, cancellationToken)
            : G3MProjectService.Update(_workspace.Data, Folder, null, UpdateOptions(touches), null, cancellationToken);
        Warnings.AddRange(result.Warnings);
        SetWriting(false);
        return result.Resources;
    }

    // A delta project passes its deletions (the original's resources the model lost); null keeps the ones the project file has.
    private G3MProjectOptions UpdateOptions(IEnumerable<(string Type, string? Name)> touches, ProjectNames? deleted = null) =>
        Options(touches.GroupBy(t => t.Type).ToDictionary(g => g.Key, g => (IReadOnlySet<string>)g.Select(t => t.Name).OfType<string>().ToHashSet()), deleted);

    /// <summary>Options that write <paramref name="only"/>; <paramref name="deleted"/> replaces the recorded deletions, and leaving it null keeps them.</summary>
    private G3MProjectOptions Options(IReadOnlyDictionary<string, IReadOnlySet<string>> only, IReadOnlyDictionary<string, IReadOnlySet<string>>? deleted, ProjectExportMode mode = ProjectExportMode.Full) =>
        deleted is null ? new() { Name = Record.Name, Mode = mode, Only = only } : new() { Name = Record.Name, Mode = mode, Only = only, Deleted = deleted };

    /// <summary>Saves to the project, then writes the data file from memory and takes a snapshot when that worked.</summary>
    public Task<SaveResult> SyncAsync(SavePipeline pipeline, IProgress<GameMakerProgress>? progress = null, CancellationToken cancellationToken = default) => SyncCoreAsync(pipeline, progress, true, cancellationToken);

    private async Task<SaveResult> SyncCoreAsync(SavePipeline pipeline, IProgress<GameMakerProgress>? progress, bool interactive, CancellationToken cancellationToken)
    {
        if (IsBusy || _reading) throw new InvalidOperationException("The project is busy.");
        if (DataFileChanged) throw new InvalidOperationException("The data file changed outside. Choose how to bring in or replace its changes first.");
        await SaveToProjectAsync(cancellationToken);
        _syncing = true;
        _lastSyncStart = DateTimeOffset.Now;
        Changed?.Invoke();
        try
        {
            var result = await (interactive ? _workspace.SaveAsync(pipeline, progress, cancellationToken) : _workspace.SaveUnattendedAsync(pipeline, cancellationToken));
            // An autosync that found the file changed asks nothing; the project shows the state and autosync waits until it is settled.
            if (result.Failure == SaveFailure.ChangedOnDisk && !interactive) DataFileChanged = true;
            if (!result.Saved) return result;
            _outOfMemory = false;
            Record = Record with { Synced = _workspace.Identity, ArchiveSource = _workspace.Archive?.Source };
            _registry.Put(Record);
            DataFileChanged = false;
            // Edits that waited for the project write, and audio the save has just put into its group file.
            if (HasPendingWrite) await SaveToProjectAsync(CancellationToken.None);
            if (_utmt is not null)
            {
                SaveState(_utmt with { Sources = [.. _sources.Values], Unsupported = [.. _unsupported] });
                return result;
            }
            var identity = _workspace.Identity;
            await WhenFree(() => Task.Run(() =>
            {
                // Nothing to write: the call only records the new data file as the base file. A delta project keeps the game's own file as its base.
                using (_workspace.Lock.Read()) return G3MProjectService.Update(_workspace.Data, Folder, IsDelta ? null : identity.Path, UpdateOptions([]));
            }), CancellationToken.None);
            await WhenFree(() => Task.Run(() =>
            {
                RecordSync("sync");
                return 0;
            }), CancellationToken.None);
            return result;
        }
        finally
        {
            _syncing = false;
            Changed?.Invoke();
        }
    }

    // A pool thread runs this, so blocking cannot deadlock.
    private G3MProject ReadProject() => G3MProjectService.OpenAsync(ProjectFile).GetAwaiter().GetResult();

    /// <summary>The project as it is now becomes the base of the next three-way merge, and one snapshot is taken.</summary>
    private void RecordSync(string label)
    {
        if (_appSettings.Current.AutomaticSnapshots)
        {
            var store = Snapshots;
            var project = ReadProject();
            var state = new Snapshot("", DateTimeOffset.Now, label,
                [.. project.Resources.Select(r => new SnapshotUnit(r.Path, r.Type, r.Hash, r.Name))], Deleted: SnapshotStore.ReadDeletions(SnapshotStore.ReadIndex(ProjectFile)));
            store.Create(Folder, state);
            try { store.Prune(_appSettings.Current.SnapshotRetention); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A scanner may still hold an older entry. The next snapshot retries pruning.
            }
        }
        SaveBase();
    }

    public bool CanRestoreSnapshots => !_workspace.IsClosed && !IsBusy && !_syncing && !_reading && !HasPendingWrite && NotSynced == 0 && !DataFileChanged;

    public Task<T> WithSnapshotsAsync<T>(Func<SnapshotStore, T> work)
    {
        if (_workspace.IsClosed || _workspace.Project != this || _syncing || _reading)
            throw new InvalidOperationException(Localizer.Current["snapshots.busy"]);
        return Exclusive(() => work(Snapshots), CancellationToken.None);
    }

    public Snapshot ReadSnapshotState(IReadOnlyList<Snapshot> history, string label = "", bool named = false)
    {
        var project = ReadProject();
        var indexed = project.Resources.Select(r => new SnapshotUnit(r.Path, r.Type, r.Hash, r.Name))
            .Concat(history.SelectMany(s => s.Units)).DistinctBy(r => r.Path, PathRules.Comparer).ToDictionary(r => r.Path, PathRules.Comparer);
        var units = new List<SnapshotUnit>();
        foreach (var (type, folder) in G3MProjectService.ResourceFolders)
        {
            var dir = SnapshotStore.Under(project.Directory, folder);
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFileSystemEntries(dir))
            {
                var name = Path.GetFileName(file);
                var path = folder + "/" + name;
                var unit = indexed.GetValueOrDefault(path) ?? new SnapshotUnit(path, type, "", Directory.Exists(file) ? name : Path.GetFileNameWithoutExtension(name));
                units.Add(unit with { Hash = FolderHash(SnapshotStore.Under(project.Directory, path)) });
            }
        }
        return new("", DateTimeOffset.Now, label, units, named, SnapshotStore.ReadDeletions(SnapshotStore.ReadIndex(ProjectFile)));
    }

    public Snapshot TakeSnapshot(SnapshotStore store, IReadOnlyList<Snapshot> history, string label)
    {
        var snapshot = store.Create(Folder, ReadSnapshotState(history, label, label.Length > 0));
        store.Prune(_appSettings.Current.SnapshotRetention);
        return snapshot;
    }

    public Task<bool> RestoreSnapshotAsync(Snapshot snapshot, Snapshot expected, IReadOnlyList<SnapshotChange> selected, string undoLabel)
    {
        if (!CanRestoreSnapshots) throw new InvalidOperationException(Localizer.Current["snapshots.restoreBusy"]);
        return WithSnapshotsAsync(store =>
        {
            var history = store.ProjectSnapshots(out _);
            var source = history.FirstOrDefault(s => s.Id == snapshot.Id) ?? throw new InvalidOperationException(Localizer.Current["snapshots.refreshNeeded"]);
            var current = ReadSnapshotState(history, undoLabel, named: true);
            var available = SnapshotStore.Differences(source, current).ToHashSet();
            if (SnapshotStore.Differences(expected, current).Count > 0 || SnapshotStore.Differences(snapshot, source).Count > 0 ||
                !selected.All(available.Contains))
                throw new InvalidOperationException(Localizer.Current["snapshots.refreshNeeded"]);
            store.Restore(ProjectFile, current, selected, IsDelta);
            return true;
        });
    }

    private string BaseFile => _userData.Combine("projects", Record.Id, "base.g3mproj");

    // The project file as this app last wrote or checked it, kept on this computer so it outlives a restart. A change made in the project folder after its time
    // (a Git pull in any app, a pasted folder) is newer, and a hash that differs from it came from outside.
    private string KnownFile => _userData.Combine("projects", Record.Id, "known.g3mproj");

    private void Know(DateTime since)
    {
        if (!File.Exists(ProjectFile)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(KnownFile) ?? ".");
        File.Copy(ProjectFile, KnownFile, true);
        File.SetLastWriteTimeUtc(KnownFile, since);
    }

    private void SaveBase()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(BaseFile) ?? ".");
        File.Copy(ProjectFile, BaseFile, true);
        Know(DateTime.UtcNow);
    }

    /// <summary>Save in Project mode: the project is written; the data file too when <paramref name="sync"/> is true, or when it is null and autosync is set to On Save.</summary>
    public async Task<SaveResult?> SaveAsync(SavePipeline pipeline, bool? sync = null, IProgress<GameMakerProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (sync ?? Settings.AutoSync == Trigger.OnSave) return await SyncAsync(pipeline, progress, cancellationToken);
        await SaveToProjectAsync(cancellationToken);
        return null;
    }

    /// <summary>Call about once a second: runs the writes whose timer ran out.</summary>
    public async Task TickAsync(DateTimeOffset now, SavePipeline pipeline)
    {
        if (IsBusy || _syncing || _reading || HasUtmtConflict || _outOfMemory || now < _retryAt) return;
        try
        {
            if (Settings is { AutoSave: Trigger.AfterDelay } && HasPendingWrite && _lastChange is { } changed && now - changed >= TimeSpan.FromSeconds(Settings.AutoSaveSeconds))
                await SaveToProjectAsync();
            if (Settings is { AutoSync: Trigger.AfterDelay } && !DataFileChanged && NotSynced > 0 && (_lastSyncStart is null || now - _lastSyncStart >= TimeSpan.FromSeconds(Settings.AutoSyncSeconds)) && _lastChange is { } last && now - last >= TimeSpan.FromSeconds(Settings.AutoSyncSeconds))
                Succeeded(await SyncCoreAsync(pipeline, null, false, CancellationToken.None));
            _failures = 0;
        }
        catch (Exception e)
        {
            // Out of memory would only run out again: see _outOfMemory. Anything else, such as a folder that stays unwritable, is tried again after a growing
            // pause (10 s up to 5 min), so the user gets one notice per attempt and not one per second.
            if (OutOfMemory.Is(e)) _outOfMemory = true;
            else _retryAt = now + TimeSpan.FromSeconds(Math.Min(300, 10 * Math.Pow(2, Math.Min(_failures++, 5))));
            throw;
        }
    }

    private DateTimeOffset _retryAt;
    private int _failures;
    private bool _outOfMemory; // no write on its own until one the user asks for goes through

    /// <summary>A sync that did not replace the data file (it is locked) is a failure the user has to hear about.</summary>
    private static void Succeeded(SaveResult result)
    {
        if (result.Failure == SaveFailure.ChangedOnDisk) return;
        if (!result.Saved) throw new IOException(result.Message ?? "The data file could not be written.");
    }

    /// <summary>The window lost focus: writes what the autosave or autosync setting ties to that event.</summary>
    public async Task FocusLostAsync(SavePipeline pipeline)
    {
        if (IsBusy || _syncing || _reading || HasUtmtConflict || _outOfMemory) return;
        try
        {
            if (Settings.AutoSync == Trigger.OnFocusLoss && NotSynced > 0 && !DataFileChanged) Succeeded(await SyncCoreAsync(pipeline, null, false, CancellationToken.None));
            else if (Settings.AutoSave == Trigger.OnFocusLoss) await SaveToProjectAsync();
        }
        catch (Exception e) when (OutOfMemory.Is(e))
        {
            _outOfMemory = true;
            throw;
        }
    }

    public void UpdateSettings(ProjectSettings settings)
    {
        Record = Record with { Settings = settings };
        _registry.Put(Record);
        Changed?.Invoke();
    }

    /// <summary>
    /// The data file moves to <paramref name="newPath"/>. Autosave and autosync run first. Move copies, checks the size and removes the
    /// original; Copy leaves it; Recreate builds the file from the project and leaves the original alone. Afterwards the workspace,
    /// the project record and the journal point at the new path.
    /// </summary>
    public async Task RelocateAsync(string newPath, RelocateMode mode, SavePipeline pipeline, CancellationToken cancellationToken = default)
    {
        newPath = Path.GetFullPath(newPath);
        if (mode == RelocateMode.Recreate) Record.RequireStudio();
        if (IsUtmt) ProjectService.ValidateUtmt(Record, newPath);
        if (File.Exists(newPath)) throw new IOException($"'{newPath}' already exists.");
        if (_workspace.IsDirty || HasPendingWrite)
        {
            var result = await SyncAsync(pipeline, null, cancellationToken);
            if (!result.Saved) throw new IOException(result.Message ?? "The data file could not be written before the move.");
        }

        var old = _workspace.Path;
        Directory.CreateDirectory(Path.GetDirectoryName(newPath) ?? ".");
        await Task.Run(() =>
        {
            if (mode == RelocateMode.Recreate) G3MProjectService.Build(ProjectFile, old, newPath);
            else
            {
                if (IsUtmt) CopyAudio(UtmtFolder.Parent(old), UtmtFolder.Parent(newPath)); // first: after a failure the move can be tried again
                File.Copy(old, newPath);
            }
        }, cancellationToken);
        if (mode == RelocateMode.Move && _workspace.Archive is null)
        {
            if (new FileInfo(newPath).Length != new FileInfo(old).Length) throw new IOException("The copy has another size than the original; the original was kept.");
            File.Delete(old);
        }

        await _workspace.RelocateAsync(newPath, _userData);
        Record = Record with { Synced = _workspace.Identity, ArchiveSource = null };
        _registry.Put(Record);
        DataFileChanged = false;
        Changed?.Invoke();
    }

    private async Task<T> Exclusive<T>(Func<T> work, CancellationToken cancellationToken, bool repeatable = false)
    {
        if (IsBusy) throw new InvalidOperationException("The project is busy.");
        _workspace.HoldEdits();
        IsBusy = true;
        Changed?.Invoke();
        try
        {
            await _workspace.TemporaryChange.WaitAsync(cancellationToken);
            try
            {
                return repeatable ? await WhenFree(Run, cancellationToken) : await Run();
            }
            finally
            {
                _workspace.TemporaryChange.Release();
            }
        }
        finally
        {
            IsBusy = false;
            _workspace.ReleaseEdits();
            Changed?.Invoke();
        }

        Task<T> Run() => Task.Run(() =>
        {
            using (_workspace.Lock.Read()) return work();
        }, cancellationToken);
    }

    // A virus scan, an indexer or a sync client often holds a fresh project file for a moment. The library puts the folder back when a write fails, so the write can be done again.
    internal static async Task<T> WhenFree<T>(Func<Task<T>> write, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return await write(); }
            catch (Exception e) when (attempt < 5 && (e is UnauthorizedAccessException || e is IOException io && (Journal.IsHeld(io) || OperatingSystem.IsWindows() && (io.HResult & 0xFFFF) is 145 or 1175))) // a folder not empty yet, a file that cannot be replaced yet
            {
                await Task.Delay(300, cancellationToken);
            }
        }
    }

    // A write that died half way is redone in full at the next open.
    private void SetWriting(bool writing)
    {
        Record = Record with { Writing = writing };
        _registry.Put(Record);
    }
}
