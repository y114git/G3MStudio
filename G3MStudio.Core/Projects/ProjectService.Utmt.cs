using G3MLib.DataFile;
using G3MLib.DataFile.Project;
using G3MStudio.Core.Localization;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Core.Projects;

public sealed partial class ProjectService
{
    public static string? UtmtScriptHash(string project) => UtmtFolder.Read(UtmtProjectImporter.Detect(project) ?? throw UtmtFolder.Unsafe(project)).Consent;

    public async Task<ProjectRecord> CreateUtmtAsync(string folder, string name, string original, string output, bool replaceOriginal = false, CancellationToken cancellationToken = default)
    {
        folder = Path.GetFullPath(folder);
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) throw UtmtFolder.Unsafe(folder);
        var main = Path.Combine(folder, UtmtProjectImporter.MainFileName);
        using (var data = await GameMakerIO.ReadAsync(original, NoProgress.Instance, cancellationToken))
        {
            var temp = Directory.CreateTempSubdirectory();
            try
            {
                var manifest = Path.Combine(temp.FullName, UtmtProjectImporter.MainFileName);
                _ = new ProjectContext(data, original, output, manifest, name);
                Directory.CreateDirectory(folder);
                File.Copy(manifest, main);
            }
            finally { CopyPackage.TryDelete(temp.FullName); }
        }
        return await KeepUtmtAsync(main, original, output, replaceOriginal: replaceOriginal, cancellationToken: cancellationToken);
    }

    public async Task<ProjectRecord> KeepUtmtAsync(string project, string original, string output, string? scriptHash = null, bool replaceOriginal = false, CancellationToken cancellationToken = default)
    {
        var info = UtmtProjectImporter.Inspect(project, allowEmpty: true);
        output = Path.GetFullPath(output);
        var existing = Registry.Projects.SingleOrDefault(p => p.UtmtMain is not null && PathRules.Same(p.ProjectFile, info.MainFile));
        if (Registry.FindByPath(output) is { } owner && owner.Id != existing?.Id) throw UtmtFolder.Unsafe(output);
        if (existing is not null)
        {
            if (!PathRules.Same(existing.Synced.Path, output) || !PathRules.Same(existing.Original.Path, original)) throw UtmtFolder.Unsafe(output);
            // Building over a data file that is there would lose edits only it has.
            if (File.Exists(output) && (ProjectLink.HasUtmtState(_userData, existing) || !replaceOriginal))
            {
                var reopen = existing with { Archived = false };
                Registry.Put(reopen);
                return reopen;
            }
            return await BuildUtmtAsync(existing, output, scriptHash, cancellationToken);
        }

        if (File.Exists(output) && !(replaceOriginal && PathRules.Same(original, output))) throw UtmtFolder.Unsafe(output);
        var identity = await DataFileIdentity.ComputeAsync(original, cancellationToken);
        var record = new ProjectRecord(Guid.NewGuid().ToString("N"), info.Name, info.Folder, identity, identity with { Path = output }, Settings.Current.Project, UtmtMain: Path.GetFileName(info.MainFile));
        ValidateUtmt(record, output);
        using (var data = await GameMakerIO.ReadAsync(original, NoProgress.Instance, cancellationToken))
            await Task.Run(() => KeepOriginal(record.Id, original, data), cancellationToken);
        return await BuildUtmtAsync(record, output, scriptHash, cancellationToken);
    }

    internal static void ValidateUtmt(ProjectRecord record, string output)
    {
        if (record.Delta || record.UtmtMain is not { Length: > 0 } main || Path.GetFileName(main) != main || !Guid.TryParseExact(record.Id, "N", out _)) throw UtmtFolder.Unsafe(record.Folder);
        if (output.StartsWith(Path.TrimEndingDirectorySeparator(record.Folder) + Path.DirectorySeparatorChar, PathRules.Comparison)) throw UtmtFolder.Unsafe(output);
    }

    internal async Task<ProjectRecord> BuildUtmtAsync(ProjectRecord record, string output, string? scriptHash, CancellationToken cancellationToken)
    {
        ValidateUtmt(record, output);
        var scratch = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var files = await Task.Run(() => UtmtFolder.Read(record.ProjectFile), cancellationToken);
            if (files.Consent != scriptHash) throw new InvalidOperationException(Localizer.Current["utmtText.consent"]);
            var source = await Task.Run(() => DeltaProject.ExtractOriginal(_userData, record.Id, Path.Combine(scratch, "base")), cancellationToken);
            var save = Directory.CreateDirectory(Path.Combine(scratch, "save")).FullName;
            using var data = await GameMakerIO.ReadAsync(source, NoProgress.Instance, cancellationToken);
            var baseline = ProjectLink.UtmtAssets(data).Keys.ToArray();
            var context = await UtmtProjectImporter.ApplyAsync(data, record.Original.Path, save, record.ProjectFile, scriptHash is not null, cancellationToken);
            if (UtmtFolder.Read(record.ProjectFile).Hashes is var now && (now.Count != files.Hashes.Count || now.Except(files.Hashes).Any())) throw new IOException(Localizer.Current["utmtText.conflict"]);
            var folder = Directory.CreateDirectory(UtmtFolder.Parent(output)).FullName;
            List<SidecarWrite> sidecars = [];
            foreach (var file in Directory.EnumerateFiles(save, "*", SearchOption.AllDirectories))
            {
                var target = UtmtFolder.Under(folder, Path.GetRelativePath(save, file));
                ValidateUtmt(record, target);
                if (PathRules.Same(target, output) || PathRules.Same(target, record.Original.Path) || target.EndsWith(SavePipeline.NextSuffix, PathRules.Comparison)) throw UtmtFolder.Unsafe(target);
                Directory.CreateDirectory(UtmtFolder.Parent(target));
                sidecars.Add(new(target, temp => File.Copy(file, temp)));
            }
            var result = await new SavePipeline(_userData).SaveAsync(data, output, sidecars: sidecars, cancellationToken: cancellationToken);
            if (!result.Saved) throw new IOException(result.Message);
            using var built = await GameMakerIO.ReadAsync(output, NoProgress.Instance, CancellationToken.None);
            var next = record with { Synced = await DataFileIdentity.ComputeAsync(output, CancellationToken.None), Archived = false, Writing = false };
            var sources = new Dictionary<string, string>();
            foreach (var code in data.Code)
                if (code?.Name?.Content is { } name && context.TryGetCodeSource(code, out var text)) sources.TryAdd(name, text);
            ProjectLink.StartUtmt(_userData, next, files, baseline, built, sources);
            Registry.Put(next);
            return next;
        }
        finally { CopyPackage.TryDelete(scratch); }
    }
}
