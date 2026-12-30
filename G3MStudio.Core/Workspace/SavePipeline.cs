using G3MLib.DataFile;
using G3MStudio.Core.Settings;

namespace G3MStudio.Core.Workspace;

public enum SaveStep { Writing, Written, Validated, BackupRotated, BackedUp, Replaced }

public enum SaveFailure { None, Locked, ReadOnly, ValidationFailed, ChangedOnDisk, GroupAudioPending, WriteBack }

/// <param name="Saved">True when the target now holds the new file.</param>
/// <param name="Failure">Why the save did not happen.</param>
/// <param name="Message">The error text for the user, when there is one.</param>
/// <param name="Holder">The program that holds the target open, when known.</param>
/// <param name="BackupFailure">Why the backup copy of the old file could not be made; the save went on without it.</param>
/// <param name="Warning">A problem after a save that worked (the saved file could not be read back for its checksum); the save stands.</param>
public sealed record SaveResult(bool Saved, SaveFailure Failure = SaveFailure.None, string? Message = null, string? Holder = null, Exception? BackupFailure = null, string? Warning = null);

/// <summary>
/// A file beside the data file that is written in the same save (an audio group file). <paramref name="Build"/> writes the new content to the path it is given and reads it back itself; an error it throws stops the save.
/// A <paramref name="Backup"/> of false (a throwaway run copy) is replaced without a copy aside and is deleted again when the save fails.
/// </summary>
public sealed record SidecarWrite(string Target, Action<string> Build, bool Backup = true);

/// <summary>Models a process kill: thrown by the test hook, it skips all cleanup like a dead process would.</summary>
public sealed class SaveInterruptedException : Exception;

/// <summary>
/// Save and Sync (design/shell.md 14.2): build the data file from memory next to the target, validate it by reading it back,
/// rotate the configured number of backups in the user data folder, then replace the target. The target is never opened for writing, so a kill at
/// any step leaves the old or the new valid file.
/// </summary>
public sealed partial class SavePipeline(UserData userData, int backupCount = 3)
{
    public const string NextSuffix = ".g3mnew";

    private const string PartSuffix = ".part";

    public int BackupCount { get; } = Math.Clamp(backupCount, 1, AppSettings.MaxBackups);

    public int LockRetries { get; init; } = 6; // 3 s in all: a virus scan or an indexer often holds a fresh file for a couple of seconds

    public TimeSpan LockRetryDelay { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Sends a written target on to where it came from (a picked file without a path); null when it arrived, else the key of the message that says why not.</summary>
    public Func<string, Task<string?>>? WriteBack { get; init; }

    /// <summary>Asked before a save: an action when another program changed what <see cref="WriteBack"/> would write over, which running accepts.</summary>
    public Func<string, Task<Action?>>? OriginalChanged { get; init; }

    public Func<string, Task<string?>>? CheckDestination { get; init; }

    internal async Task<ArchiveDocument?> PrepareAsync(string path, ArchiveDocument? archive)
    {
        if (CheckDestination is { } check && await check(archive?.Outer ?? path) is { } error)
            throw new IOException(Localization.Localizer.Current.Format(error, ("name", Path.GetFileName(archive?.Outer ?? path))));
        return archive is null ? null : await archive.PrepareAsync();
    }

    internal async Task<SaveResult> ReplaceDataAsync(string path, ArchiveDocument? archive, Func<Task<SaveResult>> write)
    {
        if (archive?.OutsideChange() is not null) throw new IOException(Localization.Localizer.Current.Format("save.changedRefused", ("name", Path.GetFileName(archive.Outer))));
        var result = await write();
        if (!result.Saved) return result;
        return archive is null ? await SendAsync(path, result) : await archive.WriteAsync(this, result);
    }

    internal async Task<SaveResult> SendAsync(string target, SaveResult result) =>
        result.Saved && WriteBack is not null && await WriteBack(target) is { } failure
            ? result with { Saved = false, Failure = SaveFailure.WriteBack, Message = Localization.Localizer.Current.Format(failure, ("name", Path.GetFileName(target))) }
            : result;

    public async Task WriteRawAsync(Workspace workspace, Action write)
    {
        using var replacement = await PrepareAsync(workspace.Path, workspace.Archive);
        if (workspace.IsClosed) throw new OperationCanceledException();
        var result = await ReplaceDataAsync(workspace.Path, replacement, async () =>
        {
            await Task.Run(write);
            return new SaveResult(true);
        });
        if (!result.Saved) throw new IOException(result.Message);
    }

    internal static void ValidatePatch(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var data = GameMakerIO.Read(stream);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            throw new IOException(e.Message, e);
        }
    }

    /// <summary>Test hook, called before each step with the temp file path.</summary>
    internal Action<SaveStep, string>? Hook { get; init; }

    /// <summary>Test hook: the free bytes of the drive that holds a path.</summary>
    internal Func<string, long>? FreeSpace { get; init; }

    private const long SpaceMargin = 16L * 1024 * 1024;

    public string BackupSlot(string target, int slot) =>
        userData.Combine("backups", UserData.KeyFor(target), $"{Path.GetFileName(target)}.{slot}");

    private async Task<SaveResult> SaveCoreAsync(GameMakerData data, string target, IProgress<GameMakerProgress>? progress, IReadOnlyList<SidecarWrite> sidecars, CancellationToken cancellationToken)
    {
        var next = target + NextSuffix;
        try
        {
            CheckRoom(target);
            Hook?.Invoke(SaveStep.Writing, next);
            // A file or link left under this name (a shared folder can carry one) is removed, never written through; CreateNew refuses one that appears meanwhile.
            await DeleteWithRetry(next, cancellationToken);
            await Task.Run(() => PagePixels.EncodeAll(data), cancellationToken); // pages the editors keep as raw pixels go back to their stored format
            await using (var stream = new FileStream(next, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                await GameMakerIO.WriteAsync(stream, data, Hook is null ? progress ?? NoProgress.Instance : new HookedProgress(progress, () => Hook(SaveStep.Writing, next)), cancellationToken);
                await Task.Run(() => stream.Flush(true), CancellationToken.None); // FlushAsync does not force the bytes to the disk; a slow drive must not stop the UI thread
            }

            Hook?.Invoke(SaveStep.Written, next);
            if (await Validate(data, next, cancellationToken) is { } problem)
            {
                TryDelete(next);
                return new SaveResult(false, SaveFailure.ValidationFailed, problem);
            }

            Hook?.Invoke(SaveStep.Validated, next);
            if (sidecars.Count > 0 && await BuildSidecars(sidecars, cancellationToken) is { } sidecarProblem)
            {
                TryDelete(next);
                return new SaveResult(false, SaveFailure.ValidationFailed, sidecarProblem);
            }

            // The old file is copied aside first; the backup slots shift only after the replace worked, so failed saves never push good backups out.
            string? partial = null;
            Exception? backupFailure = null;
            if (File.Exists(target))
            {
                try
                {
                    partial = await Task.Run(() => PrepareBackup(target, next), CancellationToken.None); // a copy of a big file must not stop the UI thread
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // A backup folder on a full or read-only drive costs the backup, never the save.
                    FailureReport.Report(e, "save-backup", new Dictionary<string, string> { ["g3mlib.version"] = FailureReport.G3MLibVersion });
                    TryDelete(BackupSlot(target, 1) + PartSuffix);
                    backupFailure = e;
                }
            }

            // The audio group files go in first: a kill between the two leaves the old data file, whose journal still holds the edits, and a file that cannot be replaced stops the save before the data file is touched.
            var (swapped, swapFailure) = sidecars.Count > 0 ? await SwapSidecars(sidecars, cancellationToken) : ([], null);
            if (swapFailure is not null)
            {
                TryDelete(next);
                if (partial is not null) TryDelete(partial);
                return swapFailure;
            }

            SaveResult result;
            try
            {
                result = await Replace(next, target, cancellationToken);
            }
            catch (Exception e) when (e is not SaveInterruptedException)
            {
                RollBack(swapped);
                throw;
            }

            if (!result.Saved) RollBack(swapped);
            else foreach (var (file, copy) in swapped) if (copy is not null) RotateBackups(file, copy);
            if (partial is null) return backupFailure is null ? result : result with { BackupFailure = backupFailure };
            if (result.Saved) RotateBackups(target, partial);
            else TryDelete(partial);
            return result;
        }
        catch (Exception e) when (e is not SaveInterruptedException)
        {
            // A folder removed while the file was open is told to the user and is no fault of the program.
            if (e is not (OperationCanceledException or DirectoryNotFoundException)) FailureReport.Report(e, "save", FailureReport.FileTags(next, data));
            TryDelete(next);
            TryDelete(BackupSlot(target, 1) + PartSuffix);
            foreach (var side in sidecars) TryDelete(side.Target + NextSuffix); // the copies stay: one may be all that is left of a file that could not be put back
            throw;
        }
    }
}
