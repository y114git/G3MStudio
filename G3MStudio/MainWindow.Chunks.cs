using G3MStudio.Core.Notifications;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio;

/// <summary>Raw edits of the data file on disk: byte patches from the hex view and whole chunks exported or replaced. Each one writes the file and loads it again.</summary>
public partial class MainWindow
{
    public void ExportChunk() => GuardedAsync(ExportChunkAsync).Forget();

    public void ImportChunk() => GuardedAsync(ImportChunkAsync).Forget();

    // These run without an awaiting caller: an escaped exception would end up unobserved, so it is reported here.
    private async Task GuardedAsync(Func<Task> run)
    {
        try
        {
            await run();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Notify(NotificationLevel.Error, e.Message);
        }
    }

    // Windows and macOS file systems ignore case by default.
    private static readonly StringComparison PathComparison = PathRules.Comparison;

    private async Task ExportChunkAsync()
    {
        if (Workspaces.Current is not { } workspace || await AskChunkAsync(workspace, "chunks.exportTitle") is not { } name) return;
        if (await PickPatchFile(Loc.Current["chunks.pickOut"], true, ".bin") is not { } output) return;
        var target = Path.GetFullPath(output);
        if (PickedCopies.SameFile(target, workspace.Path) || PickedCopies.SameFile(target, workspace.Path + ".bak"))
        {
            Notify(NotificationLevel.Warning, Loc.Current["chunks.sameFile"]);
            return;
        }

        try
        {
            await Task.Run(() =>
            {
                // Written beside the target first, so a failed export leaves an existing file untouched.
                var temp = $"{target}.{Guid.NewGuid():N}.tmp";
                try
                {
                    using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write)) ChunkPatch.Export(workspace.Path, name, file);
                    File.Move(temp, target, true);
                }
                finally
                {
                    File.Delete(temp);
                }
            });
            await Pick.DeliverAsync(output);
            Notify(NotificationLevel.Info, Loc.Current.Format("chunks.exported", ("name", name), ("file", Path.GetFileName(output))));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Notify(NotificationLevel.Error, e.Message);
        }
    }

    private async Task ImportChunkAsync()
    {
        if (Workspaces.Current is not { } workspace || await AskChunkAsync(workspace, "chunks.importTitle") is not { } name) return;
        if (await PickPatchFile(Loc.Current["chunks.pickIn"], false, ".bin") is not { } input) return;
        if (!await RawWriteOkAsync(workspace, "risky.chunkImportTitle", "risky.chunkImport", name)) return;
        try
        {
            var data = await File.ReadAllBytesAsync(input);
            if (!StillCurrent(workspace)) return; // the dialogs and the read let the user switch the open file
            await Task.Run(() => ChunkPatch.Replace(workspace.Path, name, data));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Notify(NotificationLevel.Error, e.Message);
            return;
        }

        Notify(NotificationLevel.Info, Loc.Current.Format("chunks.imported", ("name", name), ("file", Path.GetFileName(input))));
        await SendWrittenAsync(workspace.Path);
        await ReloadFromDiskAsync(workspace);
    }

    private bool StillCurrent(Workspace workspace)
    {
        if (ReferenceEquals(Workspaces.Current, workspace)) return true;
        Notify(NotificationLevel.Warning, Loc.Current["chunks.otherFile"]);
        return false;
    }

    /// <summary>Called by the hex view: warns, writes the patched bytes into the file and loads it again. True when the file was written. The open data file is looked up by path now, since the view can outlive the one it was opened for.</summary>
    internal async Task<bool> ApplyHexPatchAsync(string path, HexSource source)
    {
        var comparison = PathComparison;
        if (Workspaces.Current is not { } workspace || !string.Equals(Path.GetFullPath(workspace.Path), Path.GetFullPath(path), comparison))
        {
            Notify(NotificationLevel.Warning, Loc.Current["chunks.otherFile"]);
            return false;
        }

        if (!await RawWriteOkAsync(workspace, "risky.hexPatchTitle", "risky.hexPatch", Path.GetFileName(workspace.Path))) return false;
        if (!StillCurrent(workspace)) return false;
        try
        {
            await Task.Run(() => source.Commit(workspace.Path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notify(NotificationLevel.Error, e.Message);
            return false;
        }

        await SendWrittenAsync(workspace.Path);
        await ReloadFromDiskAsync(workspace);
        return true;
    }

    // A write that goes past the save pipeline sends the open file on itself.
    private async Task SendWrittenAsync(string path)
    {
        if (await PickedCopies.WriteBackAsync(path) is { } failure) Notify(NotificationLevel.Error, Loc.Current.Format(failure, ("name", Path.GetFileName(path))));
    }

    private async Task<string?> AskChunkAsync(Workspace workspace, string titleKey)
    {
        try
        {
            var names = ChunkPatch.Names(workspace.Path);
            if (names.Count == 0)
            {
                Notify(NotificationLevel.Warning, Loc.Current["chunks.none"]);
                return null;
            }

            return await ProjectDialogs.AskChoiceAsync(this, Loc.Current[titleKey], Loc.Current["chunks.pick"], names) is { } index ? names[index] : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notify(NotificationLevel.Error, e.Message);
            return null;
        }
    }

    // The file on disk changes under the open data, so unsaved edits are lost: the owner is asked, or the risky-action setting decides.
    private async Task<bool> RawWriteOkAsync(Workspace workspace, string titleKey, string bodyKey, string name)
    {
        if (!await ArchiveWritableAsync(workspace)) return false;
        if (!await UnsavedOkAsync(workspace, "chunks.unsavedReload")) return false;
        return await AskRiskyAsync(new RiskyRefusalException(titleKey, bodyKey, Loc.Current["chunks.reason"]), name);
    }

    // A write into an archive entry has to reach the archive, so one that cannot take it is refused before anything changes.
    private async Task<bool> ArchiveWritableAsync(Workspace workspace)
    {
        if (workspace.Archive is not { } archive || await Task.Run(archive.CanWrite)) return true;
        Notify(NotificationLevel.Warning, Loc.Current.Format("app.archiveReadOnly", ("name", Path.GetFileName(archive.Outer))));
        return false;
    }

    // Taken before the open file is closed, or the extracted files go with it.
    private ArchiveDocument? HoldArchive(string path) =>
        Workspaces.Current is { Archive: { } archive } open && PathRules.Same(open.Path, path) ? archive.Hold() : null;

    // Opens a data file again after a write that went past the save. An archive entry keeps its link to the archive, which gets what was written.
    // held stays the caller's: the open takes a hold of its own.
    private async Task ReopenAsync(string path, ArchiveDocument? held)
    {
        if (held is null)
        {
            await OpenAsync(path);
            return;
        }

        await OpenAsync(path, askAboutUnsaved: false, null, held);
        if (Workspaces.Current is not { Archive: { } linked } reopened || linked.Source != held.Source) return; // the archive still has the file from before
        if (await linked.PushAsync(PickedCopies.WriteBackAsync) is not { } failure) return;
        Notify(NotificationLevel.Error, failure);
        await reopened.ApplyBulkAsync(() => { }); // not in the archive yet: closing has to ask about it
    }

    private async Task ReloadFromDiskAsync(Workspace workspace)
    {
        try
        {
            var path = workspace.Path;
            using var held = HoldArchive(path);
            Workspaces.Close();
            // Set aside, not deleted: the recorded edits belong to the old bytes but may still be wanted.
            var journal = Journal.FileFor(Workspaces.UserData, path);
            if (File.Exists(journal)) File.Move(journal, journal + ".stale", true);
            await ReopenAsync(path, held);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notify(NotificationLevel.Error, e.Message);
        }

        // The raw write already happened: say where the file from before it is when the reopen did not succeed.
        if (Workspaces.Current is not { } reopened || !string.Equals(Path.GetFullPath(reopened.Path), Path.GetFullPath(workspace.Path), PathComparison))
        {
            Notify(NotificationLevel.Warning, Loc.Current.Format("chunks.reloadFailed", ("file", Path.GetFileName(workspace.Archive?.Outer ?? workspace.Path + ".bak"))));
        }
    }
}
