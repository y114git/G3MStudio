using Avalonia.Platform.Storage;
using G3MStudio.Core.Notifications;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio;

/// <summary>Save As, Save a Copy and the file picker behind them.</summary>
public sealed partial class MainWindow
{
    // Copies of picked files that are not in use are let go; the open one says when it holds changes its picked file has not.
    private void FollowPicked(Workspace? workspace)
    {
        if (workspace is null) return;
        var path = workspace.Archive?.Outer ?? workspace.Path; // the picked file of an archive entry is the archive
        PickedCopies.Trim(path);
        if (!PickedCopies.IsCopy(path)) return;
        // A plain picked file whose write did not arrive stays changed until one does; a working folder of an archive knows that itself.
        if (workspace.Archive is null && PickedCopies.Pending(path))
        {
            workspace.Unsent = true;
            UpdateTexts();
            Notify(NotificationLevel.Warning, Loc.Current.Format("app.unsentBack", ("name", Path.GetFileName(path))));
        }
        PickedCopies.KeepAsync(path).Forget();
    }

#if MOBILE
    private async Task RecoverPickedAsync()
    {
        PickedCopies.Use(StorageProvider);
        foreach (var (name, key) in await PickedCopies.RecoverAsync()) Notify(NotificationLevel.Warning, Loc.Current.Format(key, ("name", name)));
    }

#endif
    public void SaveAs() => PickAndSaveAsync(move: true).Forget();

    public void SaveCopy() => PickAndSaveAsync(move: false).Forget();

    /// <summary>Test hook: answers the Overwrite, Save As or Cancel question of a save over a file that another program changed.</summary>
    public Func<string, Task<DiskChangedChoice>>? DiskChangedAsker { get; set; }

    // Save As keeps the user's version in a copy; the original save is then not done either, so the answer is no for both.
    private async Task<bool> ConfirmOverwriteAsync(Workspace workspace)
    {
        var name = Path.GetFileName(workspace.Archive?.Outer ?? workspace.Path);
        var choice = await (DiskChangedAsker?.Invoke(name) ?? new DiskChangedWindow(name).AskAsync(this));
        if (choice == DiskChangedChoice.SaveCopy) await PickAndSaveAsync(move: false);
        return choice == DiskChangedChoice.Overwrite;
    }

    private async Task PickAndSaveAsync(bool move)
    {
        if (Workspaces.Current is not { } workspace || !StorageProvider.CanSave) return;
        var picked = await Pick.SaveAsync(StorageProvider, new FilePickerSaveOptions
        {
            SuggestedFileName = Path.GetFileName(workspace.Path),
            SuggestedStartLocation = Path.GetDirectoryName(workspace.Archive?.Outer ?? workspace.Path) is { } folder ? await StorageProvider.TryGetFolderFromPathAsync(folder) : null, // the folder of the file itself, not of the last pick
            FileTypeChoices = [new FilePickerFileType(Loc.Current["common.dataFileType"]) { Patterns = ["*.win", "*.unx", "*.ios", "*.droid", "audiogroup*.dat"] }],
        });
        if (picked?.TryGetLocalPath() is { } target) await SaveToAsync(target, move);
    }

    /// <summary>
    /// Writes the data file to <paramref name="target"/> through the usual save pipeline. With <paramref name="move"/> the workspace then
    /// opens the new file and the old file keeps what it had (design/shell.md 14.2 item 6). A workspace with a project moves through
    /// Project > Data File Location instead.
    /// </summary>
    public async Task<bool> SaveToAsync(string target, bool move)
    {
        if (Workspaces.Current is not { } workspace) return false;
        if (move && workspace.Project is not null)
        {
            Notify(NotificationLevel.Info, Loc.Current["save.moveWithProject"]);
            return false;
        }

        if (!ApplyCodeEditors()) return false;
        if (Workspaces.Settings.Current.CheckBeforeSave && !await CheckBeforeSaveAsync(workspace)) return false;
        var archive = workspace.Archive;
        var (version, files) = (workspace.History.Version, archive is null ? null : await Task.Run(archive.State));
        // A cloud document holds one file: the others of an archive stay in the working folder.
        var behind = archive is not null && PickedCopies.IsCopy(target) ? await Task.Run(archive.Companions) : [];
        var saved = await SaveOrSyncAsync(workspace, async () => await workspace.SaveCopyAsync(Pipeline, target), Path.GetFileName(target));
#if MOBILE
        if (saved) Mobile.Device.Index(target); // the picker made the new file empty and would go on showing 0 B
#endif
        if (saved && behind.Count > 0) Notify(NotificationLevel.Warning, Loc.Current.Format("save.cloudSingle", ("files", string.Join(", ", behind))));
        // Onto the open file itself this was a normal save: nothing moves.
        if (!saved || !move || PathRules.Same(workspace.Path, Path.GetFullPath(target))) return saved;

        // An edit that waited for the copy to end, or another document: the copy is not what is open.
        var now = archive is null ? null : await Task.Run(archive.State); // awaited first: the other two are read with nothing in between
        if (!ReferenceEquals(Workspaces.Current, workspace) || workspace.History.Version != version || now != files)
        {
            Notify(NotificationLevel.Warning, Loc.Current.Format("save.changedMeanwhile", ("name", workspace.Name)));
            return false;
        }

        var old = workspace.Path;
        // The saved copy holds everything, so the working folder of the archive goes with the old workspace.
        if (archive is not null && behind.Count == 0) archive.Discarding = true;
        // The saved copy holds the edits, so the old workspace has nothing left to ask about.
        await OpenAsync(target, askAboutUnsaved: false);
        // Only when the new file is open do the edits of the old one stop waiting for recovery: they live in the new file now.
        if (Workspaces.Current is not { } current || !PathRules.Same(current.Path, Path.GetFullPath(target)))
        {
            archive?.Discarding = false;
            return false;
        }

        // The same file again shares the journal of the workspace that just opened it.
        var oldJournal = Journal.FileFor(Workspaces.UserData, old);
        if (archive is null && oldJournal != Journal.FileFor(Workspaces.UserData, current.Path)) FileCleanup.TryDeleteFile(oldJournal); // another instance may hold it: the save itself succeeded
        return true;
    }
}
