using Avalonia.Platform.Storage;
using Avalonia.Threading;
using G3MLib.DataFile;
using G3MLib.DataFile.Project;
using G3MLib.Modding.Resources;
using G3MStudio.Core.Notifications;
using G3MStudio.Core.Projects;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio;

/// <summary>Project mode in the window: the sync state item, Enable project, autosave and autosync timers, settings and moving the data file.</summary>
public partial class MainWindow
{
    private string? _exportName;
    private int _exportDone, _exportTotal;
    private CancellationTokenSource? _exporting;
    private DispatcherTimer? _projectTimer;

    private SavePipeline Pipeline => new(Workspaces.UserData, Workspaces.Settings.Current.BackupCount) { WriteBack = PickedCopies.WriteBackAsync, OriginalChanged = PickedCopies.ChangedAsync };

    private IReadOnlyDictionary<string, string>? GitEnvironment() =>
        Core.Commands.AppCommands.Mobile ? Workspaces.Settings.Current.GitEnvironment() : null;

    private void InitProject()
    {
        _git.EnvironmentSource = GitEnvironment;
        _git.Pulled += folder =>
        {
            if (Workspaces.Current?.Project is { } pulled && PathRules.Same(pulled.Folder, folder)) _ = CheckFolderAsync();
        };
        Activated += (_, _) => ScheduleFolderCheck();
        ProjectButton.Click += (_, _) => Registry.Execute(Workspaces.Current?.Project is null ? "project.enable" : Workspaces.Current.Project is { DataFileChanged: true } or { HasUtmtConflict: true } ? "project.resolve" : "project.sync");
        _projectTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => _ = RunProjectAsync(link => link.TickAsync(DateTimeOffset.Now, Pipeline)));
        _projectTimer.Start();
        Deactivated += (_, _) =>
        {
            KeepDrafts();
            _ = RunProjectAsync(link => link.FocusLostAsync(Pipeline));
        };
        Closed += (_, _) =>
        {
            _projectTimer.Stop();
            // A running timer or a live watcher keeps the closed window reachable.
            _folderTimer?.Stop();
            _folderWatch?.Dispose();
            (_folderWatch, _watchedFolder) = (null, null);
        };
    }

    /// <summary>Called when a workspace is shown: the sync state follows the project, queued edits that fail are reported, and the one-time offer appears.</summary>
    // The offer reads folders off the UI thread; Open waits for it so the data file counts as opened once its notifications are posted.
    private Task _offer = Task.CompletedTask;

    private void ShowProject(Workspace workspace)
    {
        workspace.ConfirmOverwriteChanged = () => ConfirmOverwriteAsync(workspace);
        workspace.ConfirmReplaceFiles = files => Confirm(Loc.Current["prompt.save"], Loc.Current.Format("save.replaceAsk", ("files", string.Join(Environment.NewLine, files))));
        workspace.DataWriteFailed += e => Dispatcher.UIThread.Post(() => Notify(NotificationLevel.Warning, Loc.Current.Format("project.dataWriteFailed", ("reason", e.Message))));
        workspace.QueuedEditFailed += (_, e) => Notify(NotificationLevel.Error, Loc.Current.Format("project.queueFailed", ("reason", e.Message)));
        BindGit();
        (_reloadFailed, _folderPendingShown) = (false, false); // they were about the file before
        _plugins?.Notify(new G3MStudio.Core.Plugins.PluginEvent("workspace.opened"));
        if (workspace.Project is { } link)
        {
            link.Changed += UpdateTexts;
            WarnOfUnsupported(link);
            // A changed data file asks what to do; a project folder changed outside (a pull in another app) is taken in without a question.
            if (link.DataFileChanged) Dispatcher.UIThread.Post(() => _ = ResolveExternalChangeAsync());
            else ScheduleFolderCheck();
        }
        else if (Workspaces.Projects.AttachFailure is { } reason) OfferUtmtRebuild(workspace, reason);
        else _offer = OfferProjectAsync(workspace);
    }

    private void RunEnableProject() => Registry.Execute("project.enable");

    private string ProjectText()
    {
        if (Workspaces.Current is not { } workspace) return "";
        if (workspace.Project is not { } link) return Loc.Current["project.state.enable"];
        return link.State switch
        {
            _ when link.HasUtmtConflict => Loc.Current["project.state.conflict"],
            ProjectState.Syncing => Loc.Current["project.state.syncing"],
            ProjectState.Exporting => Loc.Current["project.state.exporting"],
            ProjectState.DataFileChanged => Loc.Current["project.state.changed"],
            ProjectState.NotSynced => Loc.Current.Format("project.state.notSynced", ("count", link.NotSynced)),
            _ => Loc.Current["project.state.synced"],
        };
    }

    private async Task RunProjectAsync(Func<ProjectLink, Task> run)
    {
        if (Workspaces.Current?.Project is not { } link) return;
        try
        {
            await ModBaseTask; // see SaveOrSyncAsync
            await run(link);
        }
        catch (Exception e) when (OutOfMemory.Is(e))
        {
            Memory.Relieve();
            Notify(NotificationLevel.Error, Loc.Current["memory.projectPaused"]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ProjectException)
        {
            NotifyWriteFailed(link, Loc.Current.Format("project.writeFailed", ("reason", e.Message)));
        }
    }

    public void EnableProject() => _ = EnableProjectAsync();

    private async Task EnableProjectAsync(bool ask = false)
    {
        if (Workspaces.Current is not { } workspace) return;
        if (workspace.Project is not null)
        {
            Notify(NotificationLevel.Info, Loc.Current["project.already"]);
            return;
        }

        var projects = Workspaces.Projects;
        string? root = null;
        var remember = false;
        var kind = Workspaces.Settings.Current.NewProjectKind;
        var askRoot = ask || projects.Registry.NeedsLocationQuestion;
        var askKind = ask || kind == ProjectKind.Ask;
        if (askRoot || askKind)
        {
            if (await ProjectDialogs.AskNewProjectAsync(this, projects.SuggestedRoot, askRoot, askKind, kind) is not { } answer) return;
            (root, remember, kind) = (answer.Root, answer.RememberRoot, answer.Kind);
            if (answer.RememberKind) Workspaces.Settings.Update(s => s with { NewProjectKind = kind });
        }

        if (kind == ProjectKind.Utmt)
        {
            await NewUtmtAsync(workspace, root, remember);
            return;
        }

        var delta = kind == ProjectKind.Delta;

        (_exportName, _exportDone, _exportTotal) = (workspace.Name, 0, 0);
        using var source = _exporting = new CancellationTokenSource();
        ShowProgress();
        string? scratch = null;
        try
        {
            if (delta) scratch = Directory.CreateTempSubdirectory("g3mstudio-base-").FullName;
            var original = scratch is null ? null : await UnpackModBaseAsync(workspace, scratch);
            if (original is not null) Notify(NotificationLevel.Info, Loc.Current.Format("project.kind.usedOriginal", ("name", workspace.Name)));
            var progress = new Progress<BatchProgress>(p => { (_exportDone, _exportTotal) = (p.Done, p.Total); ShowProgress(); });
            var link = await (delta ? projects.EnableDeltaAsync(workspace, original, root, remember, progress, source.Token) : projects.EnableAsync(workspace, root, remember, progress, source.Token));
            link.Changed += UpdateTexts;
            BindGit();
            Notify(NotificationLevel.Info, Loc.Current.Format("project.created", ("name", workspace.Name)));
            if (link.Warnings.Count > 0) Notify(NotificationLevel.Warning, Loc.Current.Format("project.warnings", ("count", link.Warnings.Count), ("first", link.Warnings[0])));
        }
        catch (OperationCanceledException)
        {
            Notify(NotificationLevel.Info, Loc.Current["project.cancelled"]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ProjectException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("project.createFailed", ("reason", e.Message)));
        }
        finally
        {
            if (scratch is not null) CopyPackage.TryDelete(scratch);
            _exportName = null;
            _exporting = null;
            Progress.IsVisible = false;
            UpdateTexts();
        }
    }

    /// <summary>
    /// The game's own data file for a delta project: the copy Studio kept when the open file was first opened, unpacked into <paramref name="scratch"/>, when the
    /// file has changed since (it is already a mod). Null when the open file is the original or no copy was kept.
    /// </summary>
    private async Task<string?> UnpackModBaseAsync(Workspace workspace, string scratch)
    {
        await ModBaseTask;
        var cache = ModBase;
        if (cache.Find(workspace.Path) is not { } entry) return null;
        return await Task.Run(() => G3MStudio.Core.ModPack.ModBaseCache.Differs(entry, workspace.Path) ? cache.TryExtract(entry, scratch) : null);
    }

    public void SyncProject()
    {
        if (Workspaces.Current is not { } workspace) return;
        if (workspace.Project is not { } link) Notify(NotificationLevel.Info, Loc.Current["project.none"]);
        else if (ApplyCodeEditors()) _ = SaveOrSyncAsync(workspace, async () => await link.SyncAsync(Pipeline));
    }

    public void ProjectOptions() => _ = ProjectOptionsAsync();

    private async Task ProjectOptionsAsync()
    {
        if (Workspaces.Current?.Project is not { } link)
        {
            Notify(NotificationLevel.Info, Loc.Current["project.none"]);
            return;
        }

        if (await ProjectDialogs.AskSettingsAsync(this, link.Settings, link.IsUtmt) is { } settings) link.UpdateSettings(settings);
    }

    public void MoveDataFile() => _ = MoveDataFileAsync();

    private async Task MoveDataFileAsync()
    {
        if (Workspaces.Current is not { Project: { } link } workspace)
        {
            Notify(NotificationLevel.Info, Loc.Current["project.none"]);
            return;
        }

        var old = workspace.Path;
        var recent = workspace.Archive?.Source ?? old;
        await ProjectDialogs.AskMoveAsync(this, old, async (path, mode) =>
        {
            try
            {
                await link.RelocateAsync(path, mode, Pipeline);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ProjectException)
            {
                return Loc.Current.Format("project.move.failed", ("reason", e.Message));
            }

            Workspaces.MoveRunProfile(old, workspace.Path);
            Workspaces.Recent.Remove(recent);
            Workspaces.Recent.Add(workspace.Path, workspace.Name, workspace.Version, DateTimeOffset.Now, workspace.Identity);
            _viewPath = workspace.Path;
            FlushView();
            Notify(NotificationLevel.Info, Loc.Current.Format("project.move.done", ("path", workspace.Path)));
            return null;
        }, recreate: !link.IsUtmt);
    }

    public void DisableProject() => _ = DisableProjectAsync();

    private async Task DisableProjectAsync()
    {
        if (Workspaces.Current is not { Project: { } link } workspace)
        {
            Notify(NotificationLevel.Info, Loc.Current["project.none"]);
            return;
        }

        if (await ProjectDialogs.AskDisableAsync(this, link.IsUtmt) is not { } delete) return;
        var deleting = Task.CompletedTask;
        if (delete) deleting = Workspaces.Projects.DisableAndDeleteAsync(workspace);
        else Workspaces.Projects.Disable(workspace);
        BindGit(); // lets go of the project folder
        UpdateTexts();
        try
        {
            await deleting;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("project.disable.failed", ("reason", e.Message)));
        }
    }

    private void BindGit()
    {
        _ = _git.BindAsync(Workspaces.Current?.Project?.Record.Folder);
        WatchProjectFolder();
    }

    private FileSystemWatcher? _folderWatch;
    private string? _watchedFolder;
    private DispatcherTimer? _folderTimer;
    private bool _folderPendingShown;

    /// <summary>Watches the project folder of the open file, so changes made outside (another Git app, a pasted folder) are taken in without a command.</summary>
    private void WatchProjectFolder()
    {
        var folder = Workspaces.Current?.Project?.Folder;
        if (folder == _watchedFolder) return;
        _folderWatch?.Dispose();
        (_folderWatch, _watchedFolder, _folderPendingShown) = (null, folder, false);
        if (folder is null || !Directory.Exists(folder)) return;
        try
        {
            var watch = new FileSystemWatcher(folder) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size };
            void Changed(string path)
            {
                // Git rewrites its own folder on every status read; only project files count.
                var relative = Path.GetRelativePath(folder, path);
                if (relative == ".git" || relative.StartsWith(".git" + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return;
                Dispatcher.UIThread.Post(() =>
                {
                    _reloadFailed = false; // the folder is not what it was then
                    ScheduleFolderCheck();
                });
            }

            watch.Changed += (_, e) => Changed(e.FullPath);
            watch.Created += (_, e) => Changed(e.FullPath);
            watch.Deleted += (_, e) => Changed(e.FullPath);
            watch.Renamed += (_, e) => Changed(e.FullPath);
            watch.Error += (_, _) => Dispatcher.UIThread.Post(ScheduleFolderCheck); // events were lost: look once
            watch.EnableRaisingEvents = true;
            _folderWatch = watch;
        }
        catch (Exception e) when (e is IOException or ArgumentException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            // No watcher (a network drive, too many watches): the check still runs on open, on focus and after a pull.
            _folderWatch = null;
        }
    }

    /// <summary>Checks the project folder a moment after the last change, so a pull or a copy of many files is taken in once.</summary>
    private void ScheduleFolderCheck()
    {
        _folderTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(1500), DispatcherPriority.Background, (_, _) =>
        {
            _folderTimer?.Stop();
            _ = CheckFolderAsync();
        });
        _folderTimer.Stop();
        _folderTimer.Start();
    }

    private async Task CheckFolderAsync()
    {
        if (Workspaces.Current is not { Project: { } link } workspace || link.DataFileChanged || link.State is ProjectState.Syncing or ProjectState.Exporting
            || _exporting is not null || _opening is not null || Progress.IsVisible) return;
        bool changed;
        try
        {
            // The quick look first; the contents are compared only when it finds something, and without the progress overlay.
            changed = await link.FolderMayHaveChangedAsync() && await link.FolderChangedAsync();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ProjectException)
        {
            return; // files still being written, or the project busy: the next change looks again
        }

        await _git.RefreshAsync();
        if (!changed || Workspaces.Current != workspace) return;
        if (link.IsUtmt)
        {
            await TakeUtmtFolderAsync(workspace, link);
            return;
        }

        if (link.NotSynced > 0 || workspace.IsDirty)
        {
            // Edits not synced yet stay as they are until the owner asks: Resolve writes them first, then takes the folder in.
            if (_folderPendingShown) return;
            _folderPendingShown = true;
            Notify(NotificationLevel.Info, Loc.Current.Format("project.folderPending", ("command", Loc.Current["cmd.project.resolve"].TrimEnd('.'))));
            return;
        }

        _folderPendingShown = false;
        await ResolveExternalChangeAsync(quiet: true);
    }

    public void ResolveExternalChange() => ResolveExternalChangeAsync().Forget();

    // Quiet: started by the app itself, so "nothing changed" is not reported.

    /// <summary>A data file that changed outside. Merging and replacing write the data file and then open it again.</summary>
    private async Task ResolveExternalChangeAsync(bool quiet = false)
    {
        // Text typed in an open code tab goes in first, so the sync before the rebuild keeps it.
        if (Workspaces.Current is not { Project: { } project } current || !ApplyCodeEditors()) return;
        _folderPendingShown = false;
        var (link, workspace) = (project, current);
        // The data file is as the last sync left it: what changed outside is the project folder (a pasted resource folder, a Git pull), and building the data file from the folder takes it in.
        var choice = ExternalChange.Overwrite;
        if (link.DataFileChanged)
        {
            if (await ProjectDialogs.AskExternalChangeAsync(this, workspace.Name, link.IsDelta) is not { } asked) return;
            choice = asked;
        }

        if (choice == ExternalChange.KeepBoth)
        {
            Workspaces.Projects.Disable(workspace);
            BindGit();
            UpdateTexts();
            return;
        }

        if (link.IsUtmt)
        {
            await ResolveUtmtAsync(workspace, link, choice);
            return;
        }

        var path = workspace.Path;
        using var held = workspace.Archive?.Hold();
        SaveResult? result = null;
        var nothingChanged = false;
        try
        {
            await WithProgressAsync(workspace.Name, async (progress, token) =>
            {
                if (choice == ExternalChange.Overwrite)
                {
                    result = await link.BringInFolderAsync(Pipeline, token);
                    nothingChanged = result is null;
                    return;
                }

                var plan = await link.PlanMergeAsync(progress, token);
                _exportTotal = 0;
                var choices = new Dictionary<string, MergeSide>();
                if (plan.Conflicts.Count > 0)
                {
                    Progress.IsVisible = false;
                    if (await ProjectDialogs.AskConflictsAsync(this, plan.Conflicts) is not { } picked) return;
                    choices = picked;
                    ShowProgress();
                }

                if (StillCurrent(workspace)) result = await link.BringInAsync(plan, choices, Pipeline, token);
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ProjectException or GameMakerSerializationException)
        {
            // A project that cannot be written into a data file (a texture page folder without its picture) is the project's state, not a crash
            Notify(NotificationLevel.Error, Loc.Current.Format("project.mergeFailed", ("reason", e.Message)));
            return;
        }

        if (result is { Saved: false } failed)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("project.mergeNotSaved", ("reason", failed.Message ?? failed.Failure.ToString())));
            // The data file is written already: show it, so that a later save does not put the old model over it.
            if (failed.Failure == SaveFailure.WriteBack && StillCurrent(workspace)) await ReopenAsync(path, held);
            return;
        }

        if (link.MissingFromFolder is { Count: > 0 } missing)
            Notify(NotificationLevel.Warning, Loc.Current.Format("project.missingInFolder", ("names", string.Join(", ", missing.Take(5)) + (missing.Count > 5 ? ", ..." : ""))));

        if (nothingChanged)
        {
            if (!quiet) Notify(NotificationLevel.Info, Loc.Current["project.nothingOutside"]);
            return;
        }

        if (result is null || !StillCurrent(workspace)) return;
        if (await ReopenAsync(path, held)) Notify(NotificationLevel.Info, Loc.Current.Format("project.merged", ("name", Path.GetFileName(path))));
    }

    /// <summary>Shows the progress overlay with Cancel while <paramref name="run"/> works; a cancel is reported and ends quietly.</summary>
    private async Task WithProgressAsync(string name, Func<IProgress<BatchProgress>, CancellationToken, Task> run)
    {
        (_exportName, _exportDone, _exportTotal) = (name, 0, 0);
        using var source = _exporting = new CancellationTokenSource();
        ShowProgress();
        try
        {
            await run(new Progress<BatchProgress>(p => { (_exportDone, _exportTotal) = (p.Done, p.Total); ShowProgress(); }), source.Token);
        }
        catch (OperationCanceledException)
        {
            Notify(NotificationLevel.Info, Loc.Current["project.cancelled"]);
        }
        finally
        {
            _exportName = null;
            _exporting = null;
            Progress.IsVisible = false;
            UpdateTexts();
        }
    }

    /// <summary>A data file did not open and its project is known: offer to write it again from the project.</summary>
    private async Task OfferRebuildAsync(string path)
    {
        if (Workspaces.Projects.Registry.FindByPath(path) is not { } record) return;
        if (!await ProjectDialogs.AskRebuildAsync(this, Path.GetFileName(path))) return;
        if (record.UtmtMain is not null)
        {
            await RebuildUtmtAsync(record);
            return;
        }

        var baseFile = Workspaces.Projects.NewestBackup(path);
        if (baseFile is null && StorageProvider.CanOpen)
        {
            var picked = await Pick.FilesAsync(StorageProvider, new FilePickerOpenOptions { Title = Loc.Current["project.rebuild.base"], AllowMultiple = false });
            baseFile = picked is [{ } first, ..] ? first.TryGetLocalPath() : null;
        }

        try
        {
            await WithProgressAsync(Path.GetFileName(path), (_, token) => Workspaces.Projects.RebuildAsync(record, baseFile, cancellationToken: token));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ProjectException)
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("project.rebuildFailed", ("reason", e.Message)));
            return;
        }

        await OpenAsync(path);
    }
}
