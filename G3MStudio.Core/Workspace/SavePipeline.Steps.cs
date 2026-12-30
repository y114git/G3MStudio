using G3MLib.DataFile;
using G3MStudio.Core.Localization;
using G3MStudio.Core.Settings;

namespace G3MStudio.Core.Workspace;

public sealed partial class SavePipeline
{
    private sealed class HookedProgress(IProgress<GameMakerProgress>? inner, Action onFirst) : IProgress<GameMakerProgress>
    {
        private int _first = 1;

        public void Report(GameMakerProgress value)
        {
            if (Interlocked.Exchange(ref _first, 0) == 1) onFirst();
            inner?.Report(value);
        }
    }

    /// <summary>Null when the file reads back with the same chunks and entry counts as the model; otherwise what differs.</summary>
    private static async Task<string?> Validate(GameMakerData data, string path, CancellationToken cancellationToken)
    {
        try
        {
            using var back = await GameMakerIO.ReadAsync(path, NoProgress.Instance, cancellationToken);
            var chunks = data.FORM.Chunks.Keys.Order().ToList();
            var backChunks = back.FORM.Chunks.Keys.Order().ToList();
            if (!chunks.SequenceEqual(backChunks)) return Mismatch(data, path, $"chunks {string.Join(",", chunks)} written, {string.Join(",", backChunks)} read");
            var counts = ResourceTypes.Counts(data);
            var backCounts = ResourceTypes.Counts(back);
            foreach (var (key, count) in counts)
                if (backCounts.GetValueOrDefault(key) != count) return Mismatch(data, path, $"{key}: {count} written, {backCounts.GetValueOrDefault(key)} read");
            return null;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or GameMakerSerializationException)
        {
            FailureReport.Report(e, "save-validate", FailureReport.FileTags(path, data));
            return e.Message;
        }
    }
    // The file read back, but not as what was written: a data file that would have been corrupt, caught before it replaced the target.
    private static string Mismatch(GameMakerData data, string path, string what)
    {
        FailureReport.Problem("save-validate", "The written data file did not read back the same: " + what, FailureReport.FileTags(path, data));
        return what;
    }

    /// <summary>The new file is about as large as the old one, so a drive with less free room than that (plus a margin) is refused before anything is written.</summary>
    private void CheckRoom(string target)
    {
        if (!File.Exists(target)) return;
        var free = FreeSpace?.Invoke(target);
        if (free is null)
        {
            try { free = DiskFull.FreeSpace(target); }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return; } // a path without a drive (a share): no check
        }

        var needed = new FileInfo(target).Length + SpaceMargin;
        if (free < needed) throw DiskFull.Error(Localizer.Current.Format("saveText.noSpace", ("needed", needed / (1024 * 1024)), ("free", free.Value / (1024 * 1024))));
    }

    /// <summary>Copies the current target next to the backup slots; the slots stay as they are until <see cref="RotateBackups"/>.</summary>
    private string PrepareBackup(string target, string next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(BackupSlot(target, 1)) ?? ".");
        var partial = BackupSlot(target, 1) + PartSuffix;
        File.Copy(target, partial, overwrite: true);
        Hook?.Invoke(SaveStep.BackupRotated, next);
        Hook?.Invoke(SaveStep.BackedUp, next);
        return partial;
    }

    /// <summary>A leftover that cannot be deleted now (a scanner holds it) must not hide the result of the save; the next save clears it.</summary>
    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // left behind
        }
    }

    /// <summary>The target was replaced: shift the slots and put the old file in slot 1. A failure here costs a backup, never the save.</summary>
    private void RotateBackups(string target, string partial)
    {
        try
        {
            ShiftSlots(target);
            File.Move(partial, BackupSlot(target, 1), overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            FailureReport.Report(e, "save-backup", new Dictionary<string, string> { ["g3mlib.version"] = FailureReport.G3MLibVersion });
            TryDelete(partial);
        }
    }

    private void ShiftSlots(string target)
    {
        // Shift only the slots that exist (they are contiguous from 1), then drop leftovers above the count after it was lowered.
        var top = 0;
        while (top < BackupCount - 1 && File.Exists(BackupSlot(target, top + 1))) top++;
        for (var slot = top; slot >= 1; slot--)
            File.Move(BackupSlot(target, slot), BackupSlot(target, slot + 1), overwrite: true);
        // Every numbered slot above the count goes, also past a gap left by a slot deleted by hand.
        var slotName = Path.GetFileName(BackupSlot(target, 1))[..^1];
        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(BackupSlot(target, 1)) ?? ".", slotName + "*"))
            if (int.TryParse(Path.GetFileName(file).AsSpan(slotName.Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var slot) && slot > BackupCount)
                File.Delete(file);
    }

    // A read only flag is not a lock: waiting does not help, and the user has to clear it.
    private static bool IsReadOnly(string target)
    {
        try
        {
            return File.GetAttributes(target).HasFlag(FileAttributes.ReadOnly);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Builds the new file of every sidecar beside it; null when all are built, else why one could not be (the files built so far are removed).</summary>
    private async Task<string?> BuildSidecars(IReadOnlyList<SidecarWrite> sidecars, CancellationToken cancellationToken)
    {
        foreach (var side in sidecars)
        {
            var temp = side.Target + NextSuffix;
            try
            {
                CheckRoom(side.Target);
                await DeleteWithRetry(temp, cancellationToken);
                await Task.Run(() => side.Build(temp), CancellationToken.None); // reads and writes a whole file: not on the UI thread
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                FailureReport.Report(e, "save-sidecar", new Dictionary<string, string> { ["g3mlib.version"] = FailureReport.G3MLibVersion });
                foreach (var built in sidecars) TryDelete(built.Target + NextSuffix);
                return $"{Path.GetFileName(side.Target)}: {e.Message}";
            }
        }

        return null;
    }

    /// <summary>
    /// Copies each sidecar aside, then replaces it with its new file. A copy that fails, or a file that cannot be replaced, puts the ones already replaced back and returns the failure. The copy is what makes
    /// that possible, so unlike the data file a sidecar is not replaced without one. Returns the (file, copy) pairs that were replaced, for <see cref="RollBack"/> and the backup rotation.
    /// </summary>
    private async Task<(List<(string File, string? Copy)> Swapped, SaveResult? Failure)> SwapSidecars(IReadOnlyList<SidecarWrite> sidecars, CancellationToken cancellationToken)
    {
        List<(string File, string? Copy)> swapped = [];
        try
        {
            foreach (var side in sidecars)
            {
                // A file that is not there yet (a group file copied to a new folder) or a throwaway one has nothing to put back: a rollback deletes it.
                string? copy = null;
                if (side.Backup && File.Exists(side.Target))
                {
                    copy = BackupSlot(side.Target, 1) + PartSuffix;
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(copy) ?? ".");
                        await Task.Run(() => File.Copy(side.Target, copy, overwrite: true), CancellationToken.None);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        FailureReport.Report(e, "save-backup", new Dictionary<string, string> { ["g3mlib.version"] = FailureReport.G3MLibVersion });
                        return Failed(new SaveResult(false, SaveFailure.ValidationFailed, Localizer.Current.Format("saveText.backupCopyFailed", ("file", Path.GetFileName(side.Target)), ("reason", e.Message))));
                    }
                }

                var result = await Replace(side.Target + NextSuffix, side.Target, cancellationToken, hook: false);
                if (!result.Saved)
                {
                    if (copy is not null) TryDelete(copy);
                    return Failed(result);
                }

                swapped.Add((side.Target, copy));
            }
        }
        catch (Exception e) when (e is not SaveInterruptedException)
        {
            RollBack(swapped);
            throw;
        }

        return (swapped, null);

        (List<(string, string?)>, SaveResult?) Failed(SaveResult result)
        {
            RollBack(swapped);
            foreach (var side in sidecars) TryDelete(side.Target + NextSuffix);
            return ([], result);
        }
    }

    /// <summary>Puts the sidecars that were replaced back from their copies. A copy that cannot be put back is left where it is, for the user to find.</summary>
    private static void RollBack(List<(string File, string? Copy)> swapped)
    {
        foreach (var (file, copy) in swapped)
        {
            try
            {
                if (copy is null) File.Delete(file);
                else
                {
                    File.Copy(copy, file, overwrite: true);
                    File.Delete(copy);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                FailureReport.Report(e, "save-rollback", new Dictionary<string, string> { ["g3mlib.version"] = FailureReport.G3MLibVersion });
            }
        }
    }

    private async Task<SaveResult> Replace(string next, string target, CancellationToken cancellationToken, bool hook = true)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(next, target, overwrite: true);
                if (hook) Hook?.Invoke(SaveStep.Replaced, next);
                return new SaveResult(true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (IsReadOnly(target))
                {
                    TryDelete(next);
                    return new SaveResult(false, SaveFailure.ReadOnly, e.Message);
                }

                if (attempt < LockRetries)
                {
                    await Task.Delay(LockRetryDelay, cancellationToken);
                    continue;
                }

                // The verified file is dropped; the edits stay in memory and in the journal, and the next Save writes it again.
                FailureReport.Report(e, "save-replace", new Dictionary<string, string> { ["failure"] = "locked", ["g3mlib.version"] = FailureReport.G3MLibVersion });
                TryDelete(next);
                return new SaveResult(false, SaveFailure.Locked, e.Message, FileHolders.Find(target));
            }
        }
    }

    // One save at a time in the program: two saves share the temp file name of a target and the write state of the model, so a second one would find the temp file
    // held by the first or see the first one's write tables cleared halfway.
    private static readonly SemaphoreSlim OneSave = new(1, 1);

    /// <summary>Writes the data file and, in the same save, the <paramref name="sidecars"/> (audio group files): all are replaced, or all stay as they were.</summary>
    public async Task<SaveResult> SaveAsync(GameMakerData data, string target, IProgress<GameMakerProgress>? progress = null, IReadOnlyList<SidecarWrite>? sidecars = null, Func<Task<Action?>>? changeModel = null, CancellationToken cancellationToken = default)
        => await SendAsync(target, await SaveLocalAsync(data, target, progress, sidecars, changeModel, cancellationToken));

    internal async Task<SaveResult> SaveLocalAsync(GameMakerData data, string target, IProgress<GameMakerProgress>? progress = null, IReadOnlyList<SidecarWrite>? sidecars = null, Func<Task<Action?>>? changeModel = null, CancellationToken cancellationToken = default)
    {
        await OneSave.WaitAsync(cancellationToken);
        try
        {
            // A temporary model change for a copy is made and undone inside this section, so no other save can write it to a real file.
            var undo = changeModel is null ? null : await changeModel();
            try
            {
                return await SaveCoreAsync(data, target, progress, sidecars ?? [], cancellationToken);
            }
            finally
            {
                if (undo is not null) await Task.Run(undo, CancellationToken.None); // it waits for readers of the model, which must not stop the window
            }
        }
        finally
        {
            OneSave.Release();
        }
    }

    // A scanner or sync client can hold a file for a moment right after it was written; a short wait ends most of those.
    private static async Task DeleteWithRetry(string path, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Delete(path);
                return;
            }
            catch (IOException) when (attempt < 4)
            {
                await Task.Delay(150 * (attempt + 1), cancellationToken);
            }
        }
    }
}
