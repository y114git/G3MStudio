using System.Text.Json;
using Avalonia.Controls;
using G3MLib.DataFile;
using G3MLib.DataFile.Project;
using G3MStudio.Core.Notifications;
using G3MStudio.Core.Projects;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio;

/// <summary>A UTMT project that stays one: starting and opening it, its scripts, changes made in its folder by other programs, and the edits it has no place for.</summary>
public sealed partial class MainWindow
{
    // An automatic reload that failed is not tried again until the folder changes.
    private bool _reloadFailed;

    private static bool IsProjectFailure(Exception e) =>
        e is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or JsonException or ProjectException or GameMakerSerializationException;

    private void RememberUtmtChoice(ProjectKind kind) => Workspaces.Settings.Update(s => s with { OpenUtmt = kind });

    /// <summary>The project just attached to the open file: its state shows in the window.</summary>
    private void FollowProject(ProjectLink link)
    {
        _reloadFailed = false;
        link.Changed += UpdateTexts;
        WarnOfUnsupported(link);
        BindGit();
        UpdateTexts();
    }

    /// <summary>A write that stopped because the files changed outside can be settled from its notice.</summary>
    private void NotifyWriteFailed(ProjectLink? link, string text)
    {
        if (link is { HasUtmtConflict: true }) Notifications.Post(NotificationLevel.Error, text, Loc.Current["project.utmt.resolve"], ResolveFrom(link));
        else Notify(NotificationLevel.Error, text);
    }

    /// <summary>Closes the open file when it is <paramref name="path"/>, which is about to be written. False when it has edits that would be lost.</summary>
    private bool LetGo(string path)
    {
        if (Workspaces.Current is not { } open || !PathRules.Same(open.Path, path)) return true;
        if (!ApplyCodeEditors()) return false;
        if (open.IsDirty)
        {
            Notify(NotificationLevel.Error, Loc.Current["project.open.saveFirst"]);
            return false;
        }

        Workspaces.Close();
        return true;
    }

    /// <summary>Starts a UTMT project for the open file: what the file is now is the base, and the project gets what is edited from here on.</summary>
    private async Task NewUtmtAsync(Workspace workspace, string? root, bool remember)
    {
        var (projects, path, name) = (Workspaces.Projects, workspace.Path, workspace.Name);
        if (!StillCurrent(workspace)) return;
        using var held = HoldArchive(path);
        if (!LetGo(path)) return;
        ProjectRecord? record = null;
        try
        {
            if (remember && root is not null) projects.Registry.RememberRoot(Path.GetFullPath(root));
            await workspace.Released;
            await ModBaseTask;
            if (Workspaces.Current is not null) return;
            await WithProgressAsync(name, async (_, token) => record = await projects.CreateUtmtAsync(projects.FreeFolder(name, root), name, path, path, true, token));
        }
        catch (Exception e) when (IsProjectFailure(e))
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("project.createFailed", ("reason", e.Message)));
        }

        if (Workspaces.Current is not null || !await ReopenAsync(path, held)) return;
        if (record is not null) Notify(NotificationLevel.Info, Loc.Current.Format("project.created", ("name", name)));
    }

    /// <summary>Builds the data file of a UTMT project this computer has not worked with yet, and opens it.</summary>
    private async Task KeepUtmtAsync(string name, UtmtImportRequest request, string? scripts)
    {
        var output = Path.GetFullPath(request.Destination);
        if (File.Exists(output) && !await Confirm(Loc.Current["project.utmt.title"], Loc.Current.Format("project.utmt.replaceAsk", ("path", output)))) return;
        var open = Workspaces.Current?.Path;
        using var held = HoldArchive(output);
        if (!LetGo(output)) return;
        ProjectRecord? record = null;
        try
        {
            await ModBaseTask;
            await WithProgressAsync(name, async (_, token) => record = await Workspaces.Projects.KeepUtmtAsync(request.ProjectPath, request.BaseDataFile, output, scripts, true, token));
        }
        finally
        {
            // The built file opens; after a failure only an output that was open comes back.
            if (record is not null ? Workspaces.Current is null || Workspaces.Current.Path == open : open is not null && PathRules.Same(open, output) && Workspaces.Current is null)
                await ReopenAsync(output, held);
        }
    }

    /// <summary>A UTMT project this computer works with already: its data file opens, and is built again when it is gone.</summary>
    private async Task OpenKnownUtmtAsync(ProjectRecord record)
    {
        var data = record.Synced.Path;
        if (record.ArchiveSource is { } source && Workspaces.Current?.Archive?.Source != source)
        {
            Workspaces.Projects.Registry.TakeOver(record with { Archived = false });
            await OpenAsync(source);
            return;
        }
        if (!File.Exists(data))
        {
            await RebuildUtmtAsync(record);
            return;
        }

        // Another project may have taken the data file over since; the one opened now gets it back, and asks because the file is not as it left it.
        if (Workspaces.Projects.Registry.FindByPath(data) is { } owner && owner.Id != record.Id && !LetGo(data)) return;
        Workspaces.Projects.Registry.TakeOver(record);
        if (Workspaces.Current is not { } current || !PathRules.Same(current.Path, data))
        {
            await OpenAsync(data);
            return;
        }

        if (current.Project is not null) return;
        if (Workspaces.Projects.Attach(current) is { } link)
        {
            FollowProject(link);
            if (link.DataFileChanged) await ResolveExternalChangeAsync();
        }
        else if (Workspaces.Projects.AttachFailure is { } reason) OfferUtmtRebuild(current, reason);
    }

    /// <summary>Asks about the project's scripts, which run with the rights of the program. The hash names exactly the scripts asked about; it is null when there are none.</summary>
    private async Task<(bool Go, string? Hash)> AllowScriptsAsync(string project)
    {
        var info = await Task.Run(() => UtmtProjectImporter.Inspect(project, allowEmpty: true));
        return (info.Scripts.Count == 0 || await Confirm(Loc.Current["project.utmt.scriptsTitle"], Loc.Current.Format("project.utmt.scriptsAsk", ("detail", string.Join(", ", info.Scripts)))), info.ScriptHash);
    }

    private void OfferUtmtRebuild(Workspace workspace, string reason)
    {
        if (Workspaces.Projects.Registry.Find(workspace.Identity) is { } record)
            Notifications.Post(NotificationLevel.Error, Loc.Current.Format("project.open.failed", ("reason", reason)), Loc.Current["project.rebuild.button"], () => RebuildUtmtAsync(record).Forget());
    }

    private async Task RebuildUtmtAsync(ProjectRecord record)
    {
        var path = record.Synced.Path;
        var before = Workspaces.Current;
        var wasOpen = before is not null && PathRules.Same(before.Path, path);
        var done = false;
        using var open = HoldArchive(path);
        ArchiveDocument? taken;
        try
        {
            // An open one is only held again, whatever source it is given.
            taken = open is null && record.ArchiveSource is null ? null : await ExtractArchiveAsync(record.ArchiveSource ?? path, CancellationToken.None, held: open);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (e is not OperationCanceledException) Notify(NotificationLevel.Error, Loc.Current.Format("project.rebuildFailed", ("reason", e.Message)));
            return;
        }

        using var held = taken;
        try
        {
            var (go, hash) = await AllowScriptsAsync(record.ProjectFile);
            if (!go || Workspaces.Current != before) return;
            if (!LetGo(path)) return;
            if (wasOpen && before is not null) await before.Released;

            await ModBaseTask;
            if (Workspaces.Current != (wasOpen ? null : before)) return;
            await WithProgressAsync(record.Name, async (_, token) =>
            {
                await Workspaces.Projects.RebuildAsync(record, scriptHash: hash, archive: held, cancellationToken: token);
                done = true;
            });
        }
        catch (Exception e) when (IsProjectFailure(e))
        {
            Notify(NotificationLevel.Error, Loc.Current.Format("project.rebuildFailed", ("reason", e.Message)));
        }

        if ((done || wasOpen && File.Exists(path)) && Workspaces.Current == (wasOpen ? null : before)) await ReopenAsync(path, held);
    }

    /// <summary>The folder changed outside: loaded at once when the settings say so and nothing can be lost, otherwise a notice offers it.</summary>
    private async Task TakeUtmtFolderAsync(Workspace workspace, ProjectLink link)
    {
        // Typed text counts as an edit once it is applied, so the state is looked at again after that.
        if (!_reloadFailed && link.CanReloadUtmtAutomatically && ApplyCodeEditors() && link.CanReloadUtmtAutomatically)
        {
            _folderPendingShown = false;
            try
            {
                await ReloadUtmtAsync(workspace, link, null, false, workspace.History.Position);
            }
            catch (Exception e) when (IsProjectFailure(e))
            {
                _reloadFailed = true;
                Notify(NotificationLevel.Error, Loc.Current.Format("project.mergeFailed", ("reason", e.Message)));
            }

            return;
        }

        if (_folderPendingShown) return;
        _folderPendingShown = true;
        Notifications.Post(NotificationLevel.Info, Loc.Current["project.utmt.folderChanged"], Loc.Current["project.utmt.load"], ResolveFrom(link));
    }

    // A notice can outlive the project it is about, and must not keep a closed file in memory.
    private Action ResolveFrom(ProjectLink link)
    {
        var id = link.Record.Id;
        return () =>
        {
            if (Workspaces.Current?.Project?.Record.Id == id) ResolveExternalChange();
        };
    }

    /// <summary>Settles what changed outside. Edits that can be written to the project go there first; whatever a reload would lose is named before it runs.</summary>
    private async Task ResolveUtmtAsync(Workspace workspace, ProjectLink link, ExternalChange choice)
    {
        try
        {
            if (link.DataFileChanged && choice == ExternalChange.BringIn)
            {
                if (!workspace.IsDirty) await link.SaveToProjectAsync(); // edits undone again have nothing to write any more
                if (link.HasPendingWrite || workspace.IsDirty)
                {
                    Notify(NotificationLevel.Warning, Loc.Current["project.utmt.bringDirty"]);
                    return;
                }

                await link.AdoptDataFileAsync();
                using var held = HoldArchive(workspace.Path);
                await ReopenAsync(workspace.Path, held);
                return;
            }

            var takeFolder = false;
            try
            {
                await link.SaveToProjectAsync();
            }
            catch (IOException) when (link.HasUtmtConflict)
            {
                if (await ProjectDialogs.AskUtmtConflictAsync(this, link.UtmtConflicts) is not { } mine) return;
                if (mine) await link.OverwriteUtmtAsync();
                takeFolder = !mine;
            }

            if (!link.DataFileChanged && !takeFolder && !await link.FolderChangedAsync())
            {
                Notify(NotificationLevel.Info, Loc.Current["project.nothingOutside"]);
                return;
            }

            var position = workspace.History.Position;
            var lost = link.UnsupportedEdits.Union(await link.PendingAssetsAsync()).Select(UtmtAssetsWindow.Text).ToList();
            if (lost.Count > 0 && !await Confirm(Loc.Current["project.utmt.lostTitle"], Loc.Current.Format("project.utmt.lostAsk", ("names", ProjectDialogs.Shorten(lost))))) return;
            var (go, hash) = await AllowScriptsAsync(link.ProjectFile);
            if (go) await ReloadUtmtAsync(workspace, link, hash, true, position);
        }
        catch (Exception e) when (IsProjectFailure(e))
        {
            NotifyWriteFailed(link, Loc.Current.Format("project.mergeFailed", ("reason", e.Message)));
        }
    }

    private async Task ReloadUtmtAsync(Workspace workspace, ProjectLink link, string? scripts, bool discard, int position)
    {
        var name = workspace.Name; // a closed file has none
        await ModBaseTask;
        if (Workspaces.Current != workspace || !ApplyCodeEditors()) return;
        if (workspace.History.Position != position)
        {
            Notify(NotificationLevel.Warning, Loc.Current["utmtText.pending"]); // edited since the check
            return;
        }

        Workspace? next = null;
        await WithLockedEditorsAsync(name, async token => next = await link.ReloadUtmtAsync(Workspaces, scripts, discard, token));
        if (next is null || Workspaces.Current != next) return; // cancelled
        ApplyDecompiler(Workspaces.Settings.Current.Decompiler);
        Notify(NotificationLevel.Info, Loc.Current.Format("project.merged", ("name", name)));
    }

    // Text typed or painted from here on would go with the tabs of the old file; a floated tab is not under the progress overlay.
    private async Task WithLockedEditorsAsync(string name, Func<CancellationToken, Task> work)
    {
        List<Control> editors = [.. _codeTabs.Values, .. _imageViews.Values];
        foreach (var editor in editors) editor.IsEnabled = false;
        try
        {
            await WithProgressAsync(name, (_, token) => work(token));
        }
        finally
        {
            foreach (var editor in editors) editor.IsEnabled = true;
        }
    }

    /// <summary>Change Project Type of a UTMT project: converts it into a new folder and leaves this one as it is.</summary>
    private async Task ConvertOpenUtmtAsync(ProjectLink link)
    {
        if (!ApplyCodeEditors()) return;
        var scratch = Directory.CreateTempSubdirectory("g3mstudio-convert-").FullName;
        try
        {
            await link.SaveToProjectAsync();
            var lost = link.UnsupportedEdits.Union(await link.PendingAssetsAsync()).Select(UtmtAssetsWindow.Text).ToList();
            if (lost.Count > 0 && !await Confirm(Loc.Current["project.convert.title"], Loc.Current.Format("project.utmt.leftAsk", ("names", ProjectDialogs.Shorten(lost))))) return;
            await OpenNewUtmtAsync(link.ProjectFile, await link.OriginalFileAsync(scratch));
        }
        catch (Exception e) when (e is UtmtImportException || IsProjectFailure(e))
        {
            NotifyWriteFailed(link, Loc.Current.Format("project.convert.failed", ("reason", e.Message)));
        }
        finally
        {
            CopyPackage.TryDelete(scratch);
        }
    }

    /// <summary>Change Project Type of a Full or Delta project to UTMT: the open data file goes on with a new UTMT project, and the old folder stays as it is.</summary>
    private async Task ConvertToUtmtAsync(Workspace workspace, ProjectLink link, string? original)
    {
        if (!ApplyCodeEditors()) return;
        var name = workspace.Name;
        await WithLockedEditorsAsync(name, token => link.ConvertToUtmtAsync(Workspaces, Workspaces.Projects.FreeFolder(link.Record.Name + "-utmt", Path.GetDirectoryName(link.Folder)), original, Pipeline, token));
        if (Workspaces.Current?.Project is not { IsUtmt: true } converted) return; // cancelled
        ApplyDecompiler(Workspaces.Settings.Current.Decompiler);
        await WithProgressAsync(name, (_, token) => converted.SaveToProjectAsync(token));
        if (converted.HasPendingWrite) return; // cancelled, the project says that it waits
        Notify(NotificationLevel.Info, Loc.Current.Format("project.convert.doneUtmt", ("folder", converted.Folder)));
        if (converted.UnsupportedEdits.Count > 0) Notifications.Post(NotificationLevel.Warning, Loc.Current.Format("project.convert.leftOut", ("names", string.Join(", ", ProjectDialogs.Shorten([.. converted.UnsupportedEdits.Select(UtmtAssetsWindow.Text)]).Split(Environment.NewLine)))), Loc.Current["cmd.project.pending"].TrimEnd('.'), ShowPendingAssets);
    }

    /// <summary>Tells once per opened project that an edit has no place in it. The list of such edits stays in Assets to Write.</summary>
    private void WarnOfUnsupported(ProjectLink link)
    {
        if (!link.IsUtmt) return;
        var known = link.UnsupportedEdits.Count;
        link.Changed += Look;

        void Look()
        {
            if (link.UnsupportedEdits.Count <= known || Workspaces.Settings.Current.HideUtmtUnsupportedWarning) return;
            link.Changed -= Look;
            Notifications.Post(NotificationLevel.Warning, Loc.Current.Format("project.utmt.unsupported", ("command", Loc.Current["cmd.project.pending"].TrimEnd('.'))), Loc.Current["project.utmt.hideWarning"],
                () => Workspaces.Settings.Update(s => s with { HideUtmtUnsupportedWarning = true }));
        }
    }

    public void ShowPendingAssets()
    {
        if (Workspaces.Current is { Project: { IsUtmt: true } link } && ApplyCodeEditors()) new UtmtAssetsWindow(link).ShowDialog(this).Forget();
    }

    // Only where the user picks what is written: everywhere else every edit is.
    private MenuItem? MarkItem(string key)
    {
        if (Workspaces.Current?.Project is not { IsUtmt: true, Settings.Marked: true } link || ResourceTypes.SplitKey(key) is not var (type, name) || UtmtAsset.Of(type, name) is not { } asset) return null;
        var marked = link.MarkedAssets.Contains(asset);
        var item = new MenuItem { Name = "MarkAsset", Header = Loc.Current[marked ? "project.utmt.unmark" : "project.utmt.mark"] };
        item.Click += (_, _) => link.Mark(asset, !marked);
        return item;
    }
}
