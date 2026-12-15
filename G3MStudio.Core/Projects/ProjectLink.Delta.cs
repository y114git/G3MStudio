using G3MLib.DataFile;
using G3MLib.DataFile.Project;
using G3MLib.Modding.Resources;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Core.Projects;

/// <summary>The writes of a delta project: only resources that differ from the game's own data file go into the folder.</summary>
public sealed partial class ProjectLink
{
    /// <summary>True for a project that holds only the changes against the game's own data file.</summary>
    public bool IsDelta => Record.Delta;

    /// <summary>
    /// The first write of a delta project: the original (<paramref name="original"/>, else the open file as it is on disk) is kept, and what the model
    /// differs in is exported. An open file with no unsaved edits that is the original itself gives an empty project.
    /// </summary>
    internal async Task StartDeltaAsync(string? original, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        original = Path.GetFullPath(original ?? _workspace.Path);
        var untouched = PathRules.Same(original, _workspace.Path) && !_workspace.IsDirty;
        using var read = untouched ? null : await GameMakerIO.ReadAsync(original, NoProgress.Instance, cancellationToken);
        await Exclusive(() =>
        {
            SetWriting(true);
            var data = read ?? _workspace.Data;
            DeltaProject.KeepOriginal(_userData, Record.Id, original, Path.GetFileName(_workspace.Path), data);
            ProjectNames only = read is null ? [] : DeltaProject.Changed(read, _workspace.Data, [], original, _workspace.Path, cancellationToken);
            ProjectNames deleted = read is null ? [] : DeltaProject.Missing(read, _workspace.Data);
            var result = G3MProjectService.Export(_workspace.Data, Folder, _workspace.Path, DeltaOptions(only, deleted), progress, cancellationToken);
            Warnings.AddRange(result.Warnings);
            DeltaProject.RecordBase(_workspace.Data, Folder, Record.Name, original);
            SetWriting(false);
            SaveBase();
            return 0;
        }, cancellationToken);
    }

    // Null deletions keep the ones the project file records.
    private G3MProjectOptions DeltaOptions(ProjectNames only, ProjectNames? deleted) => Options(only, deleted, ProjectExportMode.Delta);

    /// <summary>The original, read, for a write that has to compare (a change that named no resources); null for a full project or a write that does not need it.</summary>
    private async Task<OriginalData?> OriginalForAsync(bool full, CancellationToken cancellationToken) =>
        full && IsDelta ? await DeltaProject.ReadOriginalAsync(_userData, Record.Id, cancellationToken) : null;

    // Runs on a pool thread under the model read lock.
    private G3MProjectResult WriteDelta(bool full, List<(string Type, string? Name)> touches, OriginalData? original, CancellationToken cancellationToken)
    {
        var deleted = DeltaProject.Deleted(_userData, Record.Id, _workspace.Data);
        if (!full) return G3MProjectService.Update(_workspace.Data, Folder, null, UpdateOptions(touches, deleted), null, cancellationToken);
        var origin = original ?? throw new InvalidOperationException("The original data file was not read.");
        // No paths: the kept original sits in a scratch folder with no audio group files, so sounds in groups can be read in neither file and DeltaProject.Changed leaves them out.
        var only = DeltaProject.Changed(origin.Data, _workspace.Data, ProjectTypes(), null, null, cancellationToken);
        var result = G3MProjectService.Export(_workspace.Data, Folder, _workspace.Path, DeltaOptions(only, deleted), null, cancellationToken);
        DeltaProject.RecordBase(_workspace.Data, Folder, Record.Name, origin.Path);
        return result;
    }

    // The types the project file lists now. A pool thread runs this, so blocking cannot deadlock.
    private List<string> ProjectTypes() =>
        [.. G3MProjectService.OpenAsync(ProjectFile).GetAwaiter().GetResult().Resources.Select(r => r.Type).Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// The data file of a delta project was replaced by another version of the game (an update): it becomes the new original and the project's changes are
    /// built over it, as a port of the mod to that version. The model is the new file, read.
    /// </summary>
    private async Task RebaseOriginalAsync(CancellationToken cancellationToken) =>
        await Exclusive(() =>
        {
            DeltaProject.KeepOriginal(_userData, Record.Id, _workspace.Path, Path.GetFileName(_workspace.Path), _workspace.Data);
            DeltaProject.RecordBase(_workspace.Data, Folder, Record.Name, _workspace.Path);
            return 0;
        }, cancellationToken);
}
