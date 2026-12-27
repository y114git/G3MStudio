using G3MLib.DataFile;
using G3MLib.DataFile.Project;
using G3MLib.Modding.Resources;
using G3MStudio.Core.Localization;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Core.Projects;

/// <summary>
/// Turns a UndertaleModTool 0.9 project into a G3MStudio project. The UTMT project is a change set over a data file: the library applies it to
/// that file in memory (the same import UTMT runs), then the result is written as a full project and as a data file in <c>build</c>, and the
/// project is registered for that data file so opening it finds the project. The UTMT folder is only read.
/// </summary>
public sealed partial class UtmtProjectImporter(ProjectService projects, IReadOnlyDictionary<string, string>? gitEnvironment = null)
{
    /// <summary>The free bytes on the drive of a folder; the real drive when none is set (tests set it).</summary>
    public Func<string, long?>? FreeSpace { get; init; }

    internal static async Task<ProjectContext> ApplyAsync(GameMakerData data, string baseFile, string scratch, string main, bool scripts, CancellationToken cancellationToken)
    {
        var context = ProjectContext.CreateWithDirectories(Path.GetDirectoryName(baseFile) ?? ".", scratch, main);
        context.AllowScripts = scripts;
        // The scratch folder takes what the project writes next to the data file (audio groups, external files); nothing is backed up or restored.
        await Task.Run(() =>
        {
            var rooms = UtmtRooms.Keep(data);
            context.Import(data, new GameFileNoOpBackup());
            UtmtRooms.Restore(data, rooms);
        }, cancellationToken);
        return context;
    }

    public async Task<UtmtImportReport> ImportAsync(UtmtImportRequest request, IProgress<string>? stage = null, IProgress<BatchProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var info = Inspect(request.ProjectPath);
        var baseFile = Path.GetFullPath(request.BaseDataFile);
        if (!File.Exists(baseFile)) throw new UtmtImportException(Localizer.Current.Format("utmtText.dataFileMissing", ("file", baseFile)));
        if (info.Scripts.Count > 0 && !request.RunScripts) throw new UtmtImportException(Localizer.Current.Format("utmtText.runsScripts", ("scripts", string.Join(", ", info.Scripts))));
        var destination = Path.GetFullPath(request.Destination);
        var before = CheckDestination(info, baseFile, destination);
        RequireRoom(baseFile, destination, request.InitGit, FreeSpace);
        var name = ProjectService.SafeName(info.Name);
        var dataFile = Path.Combine(destination, "build", Path.GetFileName(baseFile));
        var scratch = Directory.CreateTempSubdirectory("g3mstudio-utmt-").FullName;
        var id = Guid.NewGuid().ToString("N")[..8];
        List<FileStream> held = [];
        try
        {
            stage?.Report("read");
            using var data = await GameMakerIO.ReadAsync(baseFile, NoProgress.Instance, cancellationToken);
            stage?.Report("import");
            var scripts = request.RunScripts && info.Scripts.Count > 0;
            if (scripts) UtmtFolder.HoldScripts(info.MainFile, request.ScriptHash, held);
            var context = await ApplyAsync(data, baseFile, scratch, info.MainFile, scripts, cancellationToken);
            stage?.Report("write");
            await WriteBuildAsync(data, dataFile, scratch, cancellationToken);
            stage?.Report("export");
            // The write left its buffers behind: they go before the export allocates its own.
            await Task.Run(() => ProcessMemory.Reclaim(false, true), CancellationToken.None);
            var exported = request.Delta
                ? await ExportChangesAsync(data, baseFile, (destination, dataFile, name, id), progress, cancellationToken)
                : await Task.Run(() => G3MProjectService.Export(data, destination, dataFile, new G3MProjectOptions { Name = name }, progress, cancellationToken), cancellationToken);
            KeepCodeSources(info.Folder, destination);
            var warnings = Notes(info, context.Warnings, exported.Warnings);
            var identity = await DataFileIdentity.ComputeAsync(dataFile, cancellationToken);
            stage?.Report("git");
            var git = await SetUpGitAsync(destination, request.InitGit, info.Name, warnings, cancellationToken);
            // Registered last: a failure or cancel before this point removes the folder and leaves no record behind.
            projects.Adopt(destination, name, identity, id);
            return new UtmtImportReport(info, destination, Path.Combine(destination, name + G3MProjectService.FileExtension), dataFile, exported.Resources, git, warnings);
        }
        catch (Exception e)
        {
            RemoveNew(destination, before);
            projects.ForgetOriginal(id);
            if (e is ProjectException or System.Text.Json.JsonException or IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or InvalidOperationException or NotSupportedException or FormatException)
                throw new UtmtImportException(e.Message, e);
            throw;
        }
        finally
        {
            foreach (var file in held) await file.DisposeAsync();
            CopyPackage.TryDelete(scratch);
        }
    }
}
