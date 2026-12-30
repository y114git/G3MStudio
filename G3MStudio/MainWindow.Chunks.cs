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
            if (!await WriteRawAsync(workspace, () => ChunkPatch.Replace(workspace.Path, name, data))) return;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Notify(NotificationLevel.Error, e.Message);
            return;
        }

        Notify(NotificationLevel.Info, Loc.Current.Format("chunks.imported", ("name", name), ("file", Path.GetFileName(input))));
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
            return await WriteRawAsync(workspace, () => source.Commit(workspace.Path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notify(NotificationLevel.Error, e.Message);
            return false;
        }
    }

    // A write that goes past the save pipeline sends the open file on itself. Cancelled before the write, nothing is delivered or signed.
    private async Task<bool> WriteRawAsync(Workspace workspace, Action write)
    {
        var (path, version) = (workspace.Path, workspace.History.Version);
        try
        {
            using var held = workspace.Archive is { } archive ? await archive.PrepareAsync() : null;
            if (!StillCurrent(workspace)) return false;
            await Task.Run(write);
            var failure = held is not null ? await held.PushAsync(null)
                : await PickedCopies.WriteBackAsync(path) is { } key ? Loc.Current.Format(key, ("name", Path.GetFileName(path))) : null;
            if (failure is not null) Notify(NotificationLevel.Error, failure);

            // The file holds the write whatever happened: only the document it was made for is loaded again, and only as it was.
            if (!StillCurrent(workspace)) return failure is null;
            if (workspace.History.Version != version)
            {
                Notify(NotificationLevel.Warning, Loc.Current.Format("save.changedMeanwhile", ("name", Path.GetFileName(path))));
                return failure is null;
            }

            Workspaces.Close();
            await workspace.Released;
            if (Workspaces.Current is not null) return failure is null;
            // The journal of the old bytes is set aside by the open itself.
            if (await ReopenAsync(path, held)) return failure is null;
            // The raw write already happened: say where the file from before it is when the reopen did not succeed.
            Notify(NotificationLevel.Warning, Loc.Current.Format("chunks.reloadFailed", ("file", Path.GetFileName(held?.Outer ?? path + ".bak"))));
            return false;
        }
        catch (OperationCanceledException) { return false; }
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
        if (!await UnsavedOkAsync(workspace, "chunks.unsavedReload")) return false;
        return await AskRiskyAsync(new RiskyRefusalException(titleKey, bodyKey, Loc.Current["chunks.reason"]), name);
    }

    // Taken before the open file is closed, or the extracted files go with it.
    private ArchiveDocument? HoldArchive(string path) =>
        Workspaces.Current is { Archive: { } archive } open && PathRules.Same(open.Path, path) ? archive.Hold() : null;

    // Opens a data file again after a write that went past the save. An archive entry keeps its link to the archive, which gets what was written.
    // held stays the caller's: the open takes a hold of its own.
    private async Task<bool> ReopenAsync(string path, ArchiveDocument? held)
    {
        var before = Workspaces.Current;
        await OpenAsync(held?.Source ?? path, askAboutUnsaved: held is null, null, held);
        return Workspaces.Current is { } next && next != before && PathRules.Same(next.Path, path) && next.Archive?.Source == held?.Source;
    }
}
