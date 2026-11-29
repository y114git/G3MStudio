using G3MLib.DataFile;
using G3MLib.DataFile.Project;
using G3MLib.Modding.Resources;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Core.Projects;

public sealed partial class UtmtProjectImporter
{
    // The result data file goes into the build folder, with what the project wrote next to it (audio groups, external files) moved from the scratch folder.
    private static async Task WriteBuildAsync(GameMakerData data, string dataFile, string scratch, CancellationToken cancellationToken)
    {
        var buildFolder = Path.GetDirectoryName(dataFile) ?? ".";
        Directory.CreateDirectory(buildFolder);
        await GameMakerIO.WriteAsync(dataFile, data, NoProgress.Instance, cancellationToken);
        foreach (var file in Directory.EnumerateFiles(scratch, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(buildFolder, Path.GetRelativePath(scratch, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target) ?? buildFolder);
            File.Move(file, target, true);
        }
    }

    // Only what the UTMT project changed: the base data file is read again, kept as the project's original, and compared with the imported model.
    private async Task<G3MProjectResult> ExportChangesAsync(GameMakerData data, string baseFile, (string Destination, string DataFile, string Name, string Id) target, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        var (destination, dataFile, name, id) = target;
        ProjectNames only, deleted;
        using (var original = await GameMakerIO.ReadAsync(baseFile, NoProgress.Instance, cancellationToken))
        {
            (only, deleted) = await Task.Run(() => (DeltaProject.Changed(original, data, [], baseFile, baseFile, cancellationToken), DeltaProject.Missing(original, data)), cancellationToken);
            await Task.Run(() => projects.KeepOriginal(id, baseFile, original), cancellationToken);
        }

        await Task.Run(() => ProcessMemory.Reclaim(false, true), CancellationToken.None);
        return await Task.Run(() =>
        {
            var result = G3MProjectService.Export(data, destination, dataFile, new G3MProjectOptions { Name = name, Mode = ProjectExportMode.Delta, Only = only, Deleted = deleted }, progress, cancellationToken);
            DeltaProject.RecordBase(data, destination, name, baseFile);
            return result;
        }, cancellationToken);
    }
}
