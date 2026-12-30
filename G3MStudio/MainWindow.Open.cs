using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using G3MLib.DataFile;
using ArchivePaths = G3MLib.Packages.ArchivePaths;
using G3MStudio.Core.Notifications;
using G3MStudio.Core.Packages;
using G3MStudio.Core.Projects;
using G3MStudio.Core.Settings;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;
using G3MStudio.Theme;

namespace G3MStudio;

public sealed partial class MainWindow
{
    private async Task PickAndOpenAsync()
    {
        if (!StorageProvider.CanOpen) return;
        var files = await Pick.FilesAsync(StorageProvider, new FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(Loc.Current["common.dataFileType"]) { Patterns = ["*.win", "*.unx", "*.ios", "*.droid", "audiogroup*.dat"] }, new FilePickerFileType(Loc.Current["apk.fileType"]) { Patterns = ["*.apk", "*.xapk", "*.apks", "*.apkm"] }, new FilePickerFileType(Loc.Current["app.archiveFiles"]) { Patterns = [.. ArchivePaths.Extensions.Select(ext => "*" + ext)] }, FilePickerFileTypes.All],
        });
        if (files is not [{ } file, ..] || file.TryGetLocalPath() is not { } path) return;
        // Picking a plain file again comes back to the copy whose changes it has not got; an archive finds its working folder by itself.
        if (!ArchivePaths.IsArchive(path) || ApkPackage.IsApk(path)) path = await PickedCopies.PendingCopyOfAsync(path, Workspaces.UserData) ?? path;
        await OpenAsync(path);
    }

    private string? FrontTabKey() => Docking.ActiveTabId is { } id ? Docking.Tabs.Get(id)?.Key : null;

    /// <summary>Pictures, sounds, GML files and exported folders dropped on an open file are imported; otherwise the first file opens and the others are ignored.</summary>
    public void OpenDropped(IEnumerable<string> paths)
    {
        var list = paths.ToList();
        if (list.Count == 0)
        {
            Notify(NotificationLevel.Warning, Loc.Current["app.dropNotLocal"]); // a link, text, or a file without a local path (a phone or a share)
            return;
        }

        // A dropped .csx runs as a script, after the same warning as Tools > Run Script (UTMT-FILE-13).
        if (Workspaces.Current is not null && list is [var script] && script.EndsWith(".csx", StringComparison.OrdinalIgnoreCase))
        {
            RunScriptAsync(script).Forget();
            return;
        }

        if (Workspaces.Current is { } open && list is [var one] && FrontTabKey() is { } front && ResourceTypes.SplitKey(front) is var (frontType, frontName))
        {
            // One picture on a sprite tab goes onto the selected frame, one sound file on a sound tab replaces its audio; anywhere else a file makes a new resource.
            if (frontType == "sprites" && FileImport.TypeOf(one) == "sprites" && Docking.ActiveTabId is { } sid && _frameViews.TryGetValue(sid, out var frames))
            {
                ReplaceFrameFromAsync(open, frontName, frames.SelectedFrame, one).Forget();
                return;
            }

            if (FileImport.TypeOf(one) == "sprites" && PictureKey(front))
            {
                ReplacePictureFromAsync(open, front, one).Forget();
                return;
            }

            if (FileImport.TypeOf(one) == "sounds" && (frontType == "embeddedAudio" || frontType == "includedFiles" && IncludedAudioCommand.IsAudio(frontName)))
            {
                ReplaceAudioBytesFromAsync(open, frontType, frontName, one).Forget();
                return;
            }

            if (frontType == "sounds" && FileImport.TypeOf(one) == "sounds")
            {
                ReplaceAudioFromAsync(open, frontName, one).Forget();
                return;
            }

            if (frontType == "fonts" && FileImport.IsFont(one))
            {
                ReplaceFontAsync(frontName, one).Forget();
                return;
            }
        }


        // A dropped UTMT project (its folder or project.json) opens as a project, not as a data file.
        if (list is [var project] && UtmtProjectImporter.Detect(project) is not null)
        {
            OpenUtmtProjectAsync(project).Forget();
            return;
        }

        // Font files count too: each one redraws the font of its name or makes a new font.
        if (Workspaces.Current is not null && list.Any(p => ResourceImport.CanImport(p) || FileImport.IsFont(p))) ImportFilePaths(list);
        else if (list.FirstOrDefault() is { } path) OpenAsync(path).Forget();
    }

    public Task OpenAsync(string path, bool askAboutUnsaved = true) => OpenAsync(path, askAboutUnsaved, null, null);

    private bool DiscardOnSwitch(Workspace? discard, int? version)
    {
        if (discard is null) return true;
        if (Workspaces.Current != discard || discard.History.Version != version || !discard.DiscardJournal()) return false;
        discard.Archive?.Discarding = true;
        return true;
    }

    private async Task<bool> DropBeforeExtractingAsync(Workspace leaving, string path)
    {
        var version = leaving.History.Version;
        using var inputs = new ArchiveInputs();
        if (await ArchiveInputAsync(inputs, path) is not { } read || !File.Exists(read)) return false;
        if (!DiscardOnSwitch(leaving, version)) return false;
        Workspaces.Close();
        await leaving.Released;
        await PickedCopies.DiscardAsync(leaving.Archive?.Outer ?? leaving.Path);
        return true;
    }

    // confirm sees the extracted file of an archive entry before it opens, and false calls the open off.
    // held is the archive whose extracted file is at path already: it is opened as it lies there.
    private async Task OpenAsync(string path, bool askAboutUnsaved, Func<string, Task<bool>>? confirm, ArchiveDocument? held, (Func<bool> Check, bool Attach)? move = null, Workspace? discard = null)
    {
        if (Workspaces.Current?.Rewriting == true) return;
        HangMonitor.Note("open data file");
        var display = ArchivePaths.Mask(path);
        // Opening another file closes the current one: unsaved edits get the same question as on close.
        if (askAboutUnsaved && Workspaces.Current is { } current && (current.IsDirty || current.Archive is not null) && !PathRules.Same(current.Path, display) && (File.Exists(display) || ArchivePaths.OuterArchive(display, output: true) is { } original && (File.Exists(original) || HasKept(display))) && (!ApplyCodeEditors() || !await AskAboutUnsavedAsync(file => discard = file))) return;
        var version = discard?.History.Version;
        if (discard is { Archive: { } dropped } && ArchivePaths.OuterArchive(display, output: true) is { } again && PickedCopies.SameFile(dropped.Outer, again))
        {
            if (!await DropBeforeExtractingAsync(discard, path)) return;
            discard = null;
        }

        bool Switch() => move?.Check() ?? DiscardOnSwitch(discard, version);
        var previous = _opening;
        var source = _opening = new CancellationTokenSource(); // takes over first, so a request that comes in meanwhile cancels this one
        if (previous is not null) await previous.CancelAsync();
        (_openingName, _openingFraction) = (Path.GetFileName(display), 0);
        ShowProgress();
        using var span = Telemetry.Measure("file.open", "file");
        var outcome = "failed";
        ArchiveDocument? archive = null;
        try
        {
            // A package opens through the folder it is unpacked into; Save builds it again from there.
            if (held is null && ApkPackage.IsApk(path) && File.Exists(path))
            {
                var unpacking = new Progress<double>(f => { _openingFraction = f; ShowProgress(); }); // made here so its reports come back to the UI thread
                var apk = path;
                path = await PickedCopies.UnpackAsync(apk, () => ApkPackage.DataFile(ApkPackage.Unpack(apk, unpacking, source.Token)), source.Token) ?? throw new FileNotFoundException(Loc.Current["apk.noData"]);
            }
            else archive = await ExtractArchiveAsync(path, source.Token, held: held);
            // A folder that comes back with changes differs from what was remembered on purpose.
            if (archive is { Unsent: false } && confirm is not null && !await confirm(archive.Local)) throw new OperationCanceledException();
            await MemoryLimit.RetryOnOutOfMemoryAsync(() => Workspaces.OpenAsync(archive?.Local ?? path, archive, new Progress<GameMakerProgress>(p => { _openingFraction = p.Fraction; ShowProgress(); }), source.Token, Switch, move?.Attach ?? true), Memory.Relieve);
            if (discard is not null) await PickedCopies.DiscardAsync(discard.Archive?.Outer ?? discard.Path);
            if (Workspaces.Current is { } opened)
            {
                outcome = "ok";
                Telemetry.FileOpened();
                var tags = FailureReport.FileTags(opened.Path, opened.Data);
                span.Tag("file.size", tags["file.size"]).Tag("data.version", tags.GetValueOrDefault("data.version") ?? "unknown");
                span.Tag("sprites", FailureReport.CountRange(opened.Data.Sprites?.Count ?? 0)).Tag("rooms", FailureReport.CountRange(opened.Data.Rooms?.Count ?? 0)).Tag("code", FailureReport.CountRange(opened.Data.Code?.Count ?? 0));
                CrashReporting.Describe("data.version", tags.GetValueOrDefault("data.version") ?? "unknown");
                ApplyDecompiler(Workspaces.Settings.Current.Decompiler);
                RememberModBaseOnOpen(opened.Path);
                await _offer;
                if (opened.Archive is { Recovered: true } back) Notify(NotificationLevel.Warning, Loc.Current.Format("app.unsentBack", ("name", Path.GetFileName(back.Outer))));
                foreach (var (key, count) in LoadChecks.Find(opened.Data)) Notify(NotificationLevel.Warning, Loc.Current.Format(key, ("count", count)));
            }
        }
        catch (OperationCanceledException)
        {
            outcome = "cancelled"; // The user (or a newer open) cancelled; nothing to report.
        }
        catch (Exception e) when (OutOfMemory.Is(e))
        {
            outcome = "out-of-memory";
            NotifyOutOfMemory("memory.opOpen");
        }
        catch (DataFileInUseException)
        {
            outcome = "in-use";
            Notify(NotificationLevel.Warning, Loc.Current.Format("app.inUse", ("name", Path.GetFileName(display))));
        }
        catch (Exception e)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("app.openFailed", ("name", Path.GetFileName(display)), ("reason", e.Message)));
            // Only a file that cannot be read as data is a candidate for a rebuild; a lock or a failing disk may be gone on the next try.
            if (ArchivePaths.OuterArchive(path) is null && File.Exists(path) && e is (G3MLib.DataFile.GameMakerSerializationException or InvalidDataException or EndOfStreamException)) OfferRebuildAsync(path).Forget();
        }
        finally
        {
            if (archive is not null && Workspaces.Current?.Archive != archive) archive.Dispose();
            Telemetry.Log(outcome == "ok" ? SentryLogLevel.Info : SentryLogLevel.Warning, "file open", ("outcome", outcome));
            if (_opening == source)
            {
                _opening = null;
                Progress.IsVisible = false;
            }
        }
    }

    private IDisposable? _progressTimer;
    private bool _progressDue, _progressFlush, _progressThrottled;
    private long _progressShownAt;

    private void ShowProgress()
    {
        // A progress report can arrive after its operation ended (Progress<T> posts to the UI thread); it must not bring the overlay back.
        if (_opening is null && _exportName is null) return;
        // Work that ends within 300 ms shows no bar at all: a flash of progress would only be noise.
        if (!Progress.IsVisible && !_progressDue)
        {
            _progressTimer ??= DispatcherTimer.RunOnce(() =>
            {
                _progressTimer = null;
                _progressDue = true;
                ShowProgress();
                _progressDue = false;
            }, TimeSpan.FromMilliseconds(Motion.ProgressDelayMs));
            return;
        }

        Progress.IsVisible = true;
        // Reports can come far faster than the eye reads them: the text changes about 15 times a second, and the report that waited is applied when the pause ends, so the last one is never lost.
        var now = Environment.TickCount64;
        if (!_progressFlush && now - _progressShownAt < 66)
        {
            if (!_progressThrottled)
            {
                _progressThrottled = true;
                DispatcherTimer.RunOnce(() =>
                {
                    _progressThrottled = false;
                    _progressFlush = true;
                    ShowProgress();
                    _progressFlush = false;
                }, TimeSpan.FromMilliseconds(66 - (now - _progressShownAt)));
            }

            return;
        }

        _progressShownAt = now;
        ProgressBar.IsIndeterminate = _exportName is not null && _exportTotal == 0;
        if (_exportName is not null)
        {
            ProgressBar.Value = _exportTotal == 0 ? 0 : (double)_exportDone / _exportTotal;
            ProgressText.FullText = _exportTotal == 0 ? Loc.Current.Format("project.working", ("name", _exportName)) : Loc.Current.Format("project.exporting", ("name", _exportName), ("done", _exportDone), ("total", _exportTotal));
            return;
        }

        ProgressBar.Value = _openingFraction;
        ProgressText.FullText = Loc.Current.Format("explorer.opening", ("name", _openingName), ("percent", (int)(_openingFraction * 100)));
    }

    /// <summary>Writes the open file. <paramref name="sync"/> only matters in Project mode: true also writes the data file, false writes the project only, null follows the autosync setting.</summary>
    private async Task<bool> SaveAsync(bool? sync = null)
    {
        if (Workspaces.Current is not { } workspace) return true;
        if (workspace.Rewriting) return false;
        // Save commits the text typed in code editors first (design/shell.md 14.2 item 1); one that does not compile stops it.
        if (!ApplyCodeEditors()) return false;
        // Writing and checking a large file takes seconds: the progress overlay with its Cancel button shows unless an export already owns it.
        using var source = new CancellationTokenSource();
        var overlay = _exporting is null;
        if (overlay)
        {
            _exporting = source;
            (_exportName, _exportDone, _exportTotal) = (workspace.Name, 0, 0);
            ShowProgress();
        }

        try
        {
            // A save that writes only the project leaves the data file as it is, so there is nothing to check
            var writesData = workspace.Project is not { } project || (sync ?? project.Settings.AutoSync == G3MStudio.Core.Projects.Trigger.OnSave);
            if (writesData && Workspaces.Settings.Current.CheckBeforeSave && !await CheckBeforeSaveAsync(workspace, source.Token)) return false;
            var saved = await SaveOrSyncAsync(workspace, async () => workspace.Project is { } link ? await link.SaveAsync(Pipeline, sync, null, source.Token) : await workspace.SaveAsync(Pipeline, null, source.Token));
            if (saved && writesData && ApkPackage.FolderOf(workspace.Path) is { } package) return await BuildApkAsync(package, source.Token);
            return saved;
        }
        finally
        {
            if (overlay)
            {
                _exporting = null;
                _exportName = null;
                Progress.IsVisible = false;
            }
        }
    }

    /// <summary>Runs a save or a sync and tells the user how it went. In Project mode Save may only write the project (null result).</summary>
    private async Task<bool> SaveOrSyncAsync(Workspace workspace, Func<Task<SaveResult?>> save, string? fileName = null)
    {
        var name = fileName ?? Path.GetFileName(workspace.Path);
        await ModBaseTask; // the base copy reads the data file; replacing the file while it does would report it as locked
        using var span = Telemetry.Measure("file.save", "file");
        try
        {
            var result = await MemoryLimit.RetryOnOutOfMemoryAsync(save, Memory.Relieve);
            if (result is null) return true;
            var outcome = result.Saved ? "ok" : result.Failure.ToString();
            span.Tag("outcome", outcome);
            if (result.Saved && FailureReport.FileTags(workspace.Path).GetValueOrDefault("file.size") is { } size) span.Tag("file.size", size);
            Telemetry.Log(result.Saved ? SentryLogLevel.Info : SentryLogLevel.Warning, "file save", ("outcome", outcome));
            var (level, text) = result switch
            {
                { Saved: true } => (NotificationLevel.Info, Loc.Current.Format("save.done", ("name", name))),
                { Failure: SaveFailure.WriteBack, Message: { } reason } => (NotificationLevel.Error, reason),
                { Failure: SaveFailure.Locked, Holder: { } holder } => (NotificationLevel.Error, Loc.Current.Format("save.locked", ("name", name), ("holder", holder))),
                { Failure: SaveFailure.ReadOnly } => (NotificationLevel.Error, Loc.Current.Format("save.readOnly", ("name", name))),
                { Failure: SaveFailure.Locked } => (NotificationLevel.Error, Loc.Current.Format("save.lockedUnknown", ("name", name))),
                { Failure: SaveFailure.ChangedOnDisk } => (NotificationLevel.Warning, Loc.Current.Format("save.changedRefused", ("name", name))),
                { Failure: SaveFailure.GroupAudioPending } => (NotificationLevel.Warning, Loc.Current.Format("save.groupAudioPending", ("name", name))),
                _ => (NotificationLevel.Error, Loc.Current.Format("save.invalid", ("name", name), ("detail", result.Message ?? ""))),
            };
            Notify(level, text);
            if (result.Saved) ReclaimAfterFile(); // the encoded pictures and write buffers of the save are garbage now
            if (result is { Saved: true, Warning: { } warning }) Notify(NotificationLevel.Warning, Loc.Current.Format("save.checksumWarning", ("name", name), ("reason", warning)));
            return result.Saved;
        }
        catch (OperationCanceledException)
        {
            // Cancelled from the progress overlay: the file on disk is untouched and the edits stay in memory and in the journal.
            return false;
        }
        catch (Exception e) when (OutOfMemory.Is(e))
        {
            // The edits stay in memory and in the journal; the user can save again after freeing memory.
            NotifyOutOfMemory("memory.opSave");
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or G3MLib.DataFile.GameMakerSerializationException or G3MLib.DataFile.Project.ProjectException)
        {
            NotifyWriteFailed(workspace.Project, Loc.Current.Format("save.failed", ("name", name), ("reason", e.Message)));
            return false;
        }
    }

    /// <summary>Command line: the first argument that is not a flag is a data file to open.</summary>
    public void OpenStartupFile(IEnumerable<string> args)
    {
        var given = args.ToList();
        if (given.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal)) is not { } path) return;
        if (path.StartsWith(Core.Links.StudioLink.Scheme, StringComparison.OrdinalIgnoreCase)) OpenLink(path);
        else if (given.Contains("--run")) OpenAndRunAsync(path, false).Forget();
        else if (given.Contains("--run-with-runtime")) OpenAndRunAsync(path, true).Forget();
        else OpenAsync(path).Forget();
    }

    /// <summary>The Explorer verb "Run game with G3MStudio": opens the file, then runs the game once it is open.</summary>
    private async Task OpenAndRunAsync(string path, bool pickRuntime)
    {
        await OpenAsync(path);
        if (Workspaces.Current is null) return;
        if (pickRuntime) await RunWithRuntimeAsync();
        else await RunGameAsync();
    }
}
