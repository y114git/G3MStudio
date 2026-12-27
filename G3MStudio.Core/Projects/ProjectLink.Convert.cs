using G3MLib.DataFile;
using G3MLib.DataFile.Project;
using G3MStudio.Core.ModPack;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Core.Projects;

/// <summary>Turns a full project into a delta project and back. Edits not in the data file yet are synced first; the Git files of the folder stay.</summary>
public sealed partial class ProjectLink
{
    /// <summary>A delta project becomes full: every resource is written, the recorded deletions are cleared and the kept original is dropped.</summary>
    public async Task ConvertToFullAsync(SavePipeline pipeline, CancellationToken cancellationToken = default)
    {
        Record.RequireStudio();
        if (!IsDelta) return;
        await SyncFirstAsync(pipeline, cancellationToken);
        await Exclusive(() =>
        {
            SetWriting(true);
            var result = G3MProjectService.Export(_workspace.Data, Folder, _workspace.Path, new G3MProjectOptions { Name = Record.Name, Deleted = new ProjectNames() }, null, cancellationToken);
            Warnings.AddRange(result.Warnings);
            SetKind(false);
            RecordSync("convert");
            return 0;
        }, cancellationToken);
        CopyPackage.TryDelete(_userData.Combine("projects", Record.Id, "original"));
    }

    /// <summary>
    /// A full project becomes delta against <paramref name="original"/>, the game's own data file. The new project is written beside the old one and built over
    /// the original first: only when that build gives the open file does it replace the folder. Returns the number of resources the build got wrong (0 when the
    /// project was converted); a wrong original changes nothing.
    /// </summary>
    public async Task<int> ConvertToDeltaAsync(string original, SavePipeline pipeline, CancellationToken cancellationToken = default)
    {
        Record.RequireStudio();
        if (IsDelta) return 0;
        await SyncFirstAsync(pipeline, cancellationToken);
        original = Path.GetFullPath(original);
        var fresh = Path.Combine(Folder, ".convert-new");
        var check = _userData.Combine("projects", Record.Id, "convert-check.win");
        CopyPackage.TryDelete(fresh);
        try
        {
            using var origin = await GameMakerIO.ReadAsync(original, NoProgress.Instance, cancellationToken);
            var wrong = await Exclusive(() =>
            {
                G3MProjectService.Export(_workspace.Data, fresh, _workspace.Path, DeltaOptions(DeltaProject.Changed(origin, _workspace.Data, [], original, _workspace.Path, cancellationToken), DeltaProject.Missing(origin, _workspace.Data)), null, cancellationToken);
                DeltaProject.RecordBase(_workspace.Data, fresh, Record.Name, original);
                Directory.CreateDirectory(Path.GetDirectoryName(check) ?? ".");
                G3MProjectService.Build(Path.Combine(fresh, Record.Name + G3MProjectService.FileExtension), original, check);
                using var stream = File.OpenRead(check);
                using var built = GameMakerIO.Read(stream);
                // The built file reads its group sounds from the original's folder, like the open file does from its own. It is read from a stream, so its texture pages kept outside the
                // data file cannot be read: a resource that matches in everything but those pictures does not count.
                return DataDiff.Compare(built, _workspace.Data, original, _workspace.Path, cancellationToken).Items.Count(i => !(i.Kind == ChangeKind.Unchecked && i.Unread is { Left: true, Part: Fingerprinter.Pictures }));
            }, cancellationToken);
            if (wrong > 0) return wrong;
            var units = (await G3MProjectService.OpenAsync(ProjectFile, null, cancellationToken)).Resources.Select(r => r.Path.Split('/')[0]).Append(Path.GetFileName(ProjectFile)).Distinct(StringComparer.Ordinal).ToList();
            await Exclusive(() =>
            {
                // The original goes first: a folder that turned delta must never be left without the file it compares with.
                DeltaProject.KeepOriginal(_userData, Record.Id, original, Path.GetFileName(_workspace.Path), origin);
                SetWriting(true);
                try
                {
                    ReplaceFolder(fresh, units);
                }
                catch
                {
                    CopyPackage.TryDelete(_userData.Combine("projects", Record.Id, "original"));
                    throw;
                }

                SetKind(true);
                RecordSync("convert");
                return 0;
            }, cancellationToken);
            return 0;
        }
        finally
        {
            CopyPackage.TryDelete(fresh);
            FileCleanup.TryDeleteFile(check);
        }
    }

    internal async Task SyncFirstAsync(SavePipeline pipeline, CancellationToken cancellationToken)
    {
        if (DataFileChanged) throw new InvalidOperationException("The data file changed outside. Choose how to bring in or replace its changes first.");
        if (!_workspace.IsDirty && NotSynced == 0 && !HasPendingWrite) return;
        var result = await SyncAsync(pipeline, null, cancellationToken);
        if (!result.Saved) throw new IOException(result.Message ?? "The data file could not be written before the project type changed.");
    }

    // The old resource folders and project file go aside, the new ones move in, and the old ones are deleted; a failed move puts the old ones back.
    private void ReplaceFolder(string fresh, List<string> units)
    {
        var old = Path.Combine(Folder, ".convert-old");
        CopyPackage.TryDelete(old);
        Directory.CreateDirectory(old);
        List<string> movedOut = [], movedIn = [];
        try
        {
            foreach (var unit in units.Where(u => Exists(Path.Combine(Folder, u))))
            {
                Move(Path.Combine(Folder, unit), Path.Combine(old, unit));
                movedOut.Add(unit);
            }

            foreach (var entry in Directory.EnumerateFileSystemEntries(fresh).ToList())
            {
                var target = Path.Combine(Folder, Path.GetFileName(entry));
                Move(entry, target);
                movedIn.Add(target);
            }
        }
        catch
        {
            foreach (var target in movedIn)
                if (Directory.Exists(target)) Directory.Delete(target, true); else File.Delete(target);
            foreach (var unit in movedOut) Move(Path.Combine(old, unit), Path.Combine(Folder, unit));
            throw;
        }

        CopyPackage.TryDelete(old);
    }

    private static void Move(string from, string to)
    {
        if (Directory.Exists(from)) Directory.Move(from, to);
        else File.Move(from, to, true);
    }

    private void SetKind(bool delta)
    {
        Record = Record with { Delta = delta, Writing = false };
        _registry.Put(Record);
    }
}
