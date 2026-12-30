using G3MLib.DataFile;
using G3MLib.DataFile.Project;
using G3MStudio.Core.Localization;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Core.Projects;

public sealed partial class ProjectService
{
    public async Task<ProjectRecord> CreateUtmtAsync(string folder, string name, string original, string output, bool overwrite = false, CancellationToken cancellationToken = default)
    {
        folder = Path.GetFullPath(folder);
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) throw UtmtFolder.Unsafe(folder);
        var main = Path.Combine(folder, UtmtProjectImporter.MainFileName);
        using (var data = await GameMakerIO.ReadAsync(original, NoProgress.Instance, cancellationToken)) WriteMain(data, original, output, main, name);
        try
        {
            return await KeepUtmtAsync(main, original, output, overwrite: overwrite, cancellationToken: cancellationToken);
        }
        catch
        {
            if (FindUtmt(main) is not null) throw; // the data file is written and the project can be opened again
            FileCleanup.TryDeleteFile(main);
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            throw;
        }
    }

    private static void WriteMain(GameMakerData data, string original, string output, string main, string name)
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var manifest = Path.Combine(temp.FullName, UtmtProjectImporter.MainFileName);
            _ = new ProjectContext(data, original, output, manifest, name);
            Directory.CreateDirectory(UtmtFolder.Parent(main));
            File.Copy(manifest, main);
        }
        finally { CopyPackage.TryDelete(temp.FullName); }
    }

    /// <summary>
    /// Starts a UTMT project in <paramref name="folder"/> for the data file of a Full or Delta project, which stays in its folder, archived. Open the data file again afterwards:
    /// the first write brings in everything that differs from <paramref name="original"/>, the game's own data file (null: the one a Delta project keeps).
    /// </summary>
    public async Task<ProjectRecord> ConvertToUtmtAsync(ProjectLink link, string folder, string? original, SavePipeline pipeline, CancellationToken cancellationToken = default)
    {
        link.Record.RequireStudio();
        folder = Path.GetFullPath(folder);
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) throw UtmtFolder.Unsafe(folder);
        await link.SyncFirstAsync(pipeline, cancellationToken);
        var scratch = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var source = original is null ? DeltaProject.ExtractOriginal(_userData, link.Record.Id, scratch) : Path.GetFullPath(original);
            var identity = await DataFileIdentity.ComputeAsync(source, cancellationToken);
            var (old, main) = (link.Record, Path.Combine(folder, UtmtProjectImporter.MainFileName));
            // Writing: the folder has none of the changes yet, so the first write compares everything.
            var record = new ProjectRecord(Guid.NewGuid().ToString("N"), old.Name, folder, identity, old.Synced, old.Settings with { Marked = false }, Writing: true, UtmtMain: UtmtProjectImporter.MainFileName) { ArchiveSource = old.ArchiveSource };
            ValidateUtmt(record, old.Synced.Path);
            using var data = await GameMakerIO.ReadAsync(source, NoProgress.Instance, cancellationToken);
            var outside = await Task.Run(() =>
            {
                var changed = link.ChangedOutsideAssets(data);
                WriteMain(data, source, old.Synced.Path, main, old.Name);
                return changed;
            }, cancellationToken);
            try
            {
                await Task.Run(async () =>
                {
                    KeepOriginal(record.Id, source, data);
                    await link.StartConvertedAsync(record, UtmtFolder.Read(main), data, outside);
                }, cancellationToken);
            }
            catch
            {
                FileCleanup.TryDeleteFile(main);
                ForgetOriginal(record.Id);
                throw;
            }

            Registry.TakeOver(record);
            return record;
        }
        finally { CopyPackage.TryDelete(scratch); }
    }

    /// <summary>The project this computer already works with in place, or null.</summary>
    public ProjectRecord? FindUtmt(string main) => Registry.Projects.SingleOrDefault(p => p.UtmtMain is not null && PathRules.Same(p.ProjectFile, main));

    /// <summary>Works with a UTMT project where it is: builds <paramref name="output"/> from <paramref name="original"/> and the folder. An output that exists is replaced (with a backup) only with <paramref name="overwrite"/>.</summary>
    public async Task<ProjectRecord> KeepUtmtAsync(string project, string original, string output, string? scriptHash = null, bool overwrite = false, CancellationToken cancellationToken = default)
    {
        using var archive = ArchiveDocument.Find(output);
        var info = UtmtProjectImporter.Inspect(project, allowEmpty: true);
        output = Path.GetFullPath(output);
        var existing = FindUtmt(info.MainFile);
        if (Registry.FindByPath(output) is { } owner && owner.Id != existing?.Id) throw UtmtFolder.Unsafe(output);
        if (existing is not null)
        {
            if (!PathRules.Same(existing.Synced.Path, output) || !PathRules.Same(existing.Original.Path, original)) throw UtmtFolder.Unsafe(output);
            // Building over a data file that is there would lose edits only it has.
            if (File.Exists(output) && (ProjectLink.HasUtmtState(_userData, existing) || !overwrite))
            {
                var reopen = existing with { Archived = false };
                Registry.Put(reopen);
                return reopen;
            }
            return await BuildUtmtAsync(existing, output, scriptHash, archive, cancellationToken);
        }

        if (File.Exists(output) && !overwrite) throw UtmtFolder.Unsafe(output);
        var identity = await DataFileIdentity.ComputeAsync(original, cancellationToken);
        var record = new ProjectRecord(Guid.NewGuid().ToString("N"), info.Name, info.Folder, identity, identity with { Path = output }, Settings.Current.Project, UtmtMain: Path.GetFileName(info.MainFile)) { ArchiveSource = archive?.Source };
        ValidateUtmt(record, output);
        try
        {
            using (var data = await GameMakerIO.ReadAsync(original, NoProgress.Instance, cancellationToken))
                await Task.Run(() => KeepOriginal(record.Id, original, data), cancellationToken);
            return await BuildUtmtAsync(record, output, scriptHash, archive, cancellationToken);
        }
        catch
        {
            if (Registry.Get(record.Id) is null) ForgetOriginal(record.Id); // with a record the output is already replaced, and opening the project again builds on the kept original
            throw;
        }
    }

    internal static void ValidateUtmt(ProjectRecord record, string output)
    {
        if (record.Delta || record.UtmtMain is not { Length: > 0 } main || Path.GetFileName(main) != main || !Guid.TryParseExact(record.Id, "N", out _)) throw UtmtFolder.Unsafe(record.Folder);
        if (output.StartsWith(UtmtFolder.Prefix(record.Folder), PathRules.Comparison)) throw UtmtFolder.Unsafe(output);
    }

    public Func<SavePipeline>? Pipeline { get; set; }

    // Off the caller's thread as a whole: reading the folder and comparing the built file take seconds in a big project.
    internal async Task<ProjectRecord> BuildUtmtAsync(ProjectRecord record, string output, string? scriptHash, ArchiveDocument? archive, CancellationToken cancellationToken, bool reload = false)
    {
        // The working copy is the same after a picked archive is picked again, its path is not: the record follows it.
        if (record.ArchiveSource is null != archive is null || archive is not null && !PathRules.Same(output, archive.Local)) throw UtmtFolder.Unsafe(output);
        record = record with { ArchiveSource = archive?.Source };
        var pipeline = Pipeline?.Invoke() ?? new SavePipeline(_userData);
        using var held = await pipeline.PrepareAsync(output, archive);
        var next = await Task.Run(() => BuildUtmtCoreAsync(record, output, scriptHash, pipeline, held, cancellationToken), cancellationToken);
        if (!reload) Registry.TakeOver(next);
        return next;
    }

    private async Task<ProjectRecord> BuildUtmtCoreAsync(ProjectRecord record, string output, string? scriptHash, SavePipeline pipeline, ArchiveDocument? replacement, CancellationToken cancellationToken)
    {
        ValidateUtmt(record, output);
        var scratch = Directory.CreateTempSubdirectory().FullName;
        List<FileStream> held = [];
        try
        {
            var files = UtmtFolder.Read(record.ProjectFile);
            if (files.Consent != scriptHash) throw new InvalidOperationException(Localizer.Current["utmtText.consent"]);
            var source = DeltaProject.ExtractOriginal(_userData, record.Id, Path.Combine(scratch, "base"));
            var save = Directory.CreateDirectory(Path.Combine(scratch, "save")).FullName;
            using var data = await GameMakerIO.ReadAsync(source, NoProgress.Instance, cancellationToken);
            var baseline = ProjectLink.UtmtAssets(data).Keys.ToArray();
            if (scriptHash is not null) UtmtFolder.HoldScripts(record.ProjectFile, scriptHash, held);

            // Sounds of the audio groups are read beside the original, or beside the output when the original is gone.
            var context = await UtmtProjectImporter.ApplyAsync(data, File.Exists(record.Original.Path) ? record.Original.Path : output, save, record.ProjectFile, scriptHash is not null, cancellationToken);
            if (UtmtFolder.Read(record.ProjectFile).Hashes is var now && (now.Count != files.Hashes.Count || now.Except(files.Hashes).Any())) throw new IOException(Localizer.Current["utmtText.conflict"]);
            var folder = Directory.CreateDirectory(UtmtFolder.Parent(output)).FullName;
            List<SidecarWrite> sidecars = [];
            foreach (var file in Directory.EnumerateFiles(save, "*", SearchOption.AllDirectories))
            {
                var target = UtmtFolder.Under(folder, Path.GetRelativePath(save, file));
                ValidateUtmt(record, target);
                if (PathRules.Same(target, output) || PathRules.Same(target, record.Original.Path) || target.EndsWith(SavePipeline.NextSuffix, PathRules.Comparison)) throw UtmtFolder.Unsafe(target);
                Directory.CreateDirectory(UtmtFolder.Parent(target));
                replacement?.Include(target);
                sidecars.Add(new(target, temp => File.Copy(file, temp)));
            }
            // Listed before the data file is replaced, so a failure after that leaves a project that can be opened again.
            var added = Registry.Get(record.Id) is null;
            if (added) Registry.Put(record);
            var saved = false;
            try
            {
                var result = await pipeline.ReplaceDataAsync(output, replacement, async () =>
                {
                    var local = await pipeline.SaveLocalAsync(data, output, sidecars: sidecars, cancellationToken: cancellationToken);
                    saved = local.Saved;
                    return local;
                });
                if (!result.Saved) throw new IOException(result.Message);
            }
            finally
            {
                if (added && !saved) Registry.Remove(record.Id);
            }

            using var built = await GameMakerIO.ReadAsync(output, NoProgress.Instance, CancellationToken.None);
            var next = record with { Synced = await DataFileIdentity.ComputeAsync(output, CancellationToken.None), Archived = false, Writing = false };
            var sources = new Dictionary<string, string>();
            foreach (var code in data.Code)
                if (code?.Name?.Content is { } name && context.TryGetCodeSource(code, out var text)) sources.TryAdd(name, text);
            ProjectLink.StartUtmt(_userData, next, files, baseline, built, sources);
            return next;
        }
        finally
        {
            foreach (var file in held) await file.DisposeAsync();
            CopyPackage.TryDelete(scratch);
        }
    }
}
