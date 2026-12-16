using System.IO.Compression;
using System.Text.Json;
using G3MLib.DataFile;
using G3MLib.DataFile.Project;
using G3MStudio.Core.ModPack;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Core.Projects;

/// <summary>Resource names per project type (the library's type names, as in <see cref="G3MProjectOptions.Only"/>).</summary>
public sealed class ProjectNames : Dictionary<string, IReadOnlySet<string>>
{
    public ProjectNames() : base(StringComparer.Ordinal) { }
}

/// <summary>
/// A delta project holds only the resources that differ from the game's own data file (the library's delta mode). The original data file is kept once,
/// gzipped, in the project's folder in Studio's data folder, with the names of its resources: a write that cannot name what it changed compares the model with
/// that copy, and a resource the original has and the model lost is recorded as deleted, so building the project over the original (or over a newer version
/// of the game) gives the mod.
/// </summary>
public static class DeltaProject
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private static string Folder(UserData userData, string id) => userData.Combine("projects", id, "original");

    /// <summary>Keeps <paramref name="source"/> as the original of the project and lists its resources (<paramref name="data"/> is that file, read). Replaces an earlier copy.</summary>
    public static void KeepOriginal(UserData userData, string id, string source, string fileName, GameMakerData data)
    {
        var folder = Folder(userData, id);
        Directory.CreateDirectory(folder);
        var part = Path.Combine(folder, "data.gz.part");
        using (var input = File.OpenRead(source))
        using (var output = new GZipStream(File.Create(part), CompressionLevel.Fastest))
            input.CopyTo(output);
        File.Move(part, Path.Combine(folder, "data.gz"), true);
        UserData.WriteAllTextAtomic(Path.Combine(folder, "original.json"), JsonSerializer.Serialize(new Kept(fileName, NamesOf(data).ToDictionary(p => p.Key, p => p.Value.Order(StringComparer.Ordinal).ToArray())), Json));
    }

    private sealed record Kept(string FileName, Dictionary<string, string[]> Names);

    private static Kept? Read(UserData userData, string id)
    {
        try
        {
            return JsonSerializer.Deserialize<Kept>(File.ReadAllText(Path.Combine(Folder(userData, id), "original.json")), Json);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>True when the project has its original.</summary>
    public static bool HasOriginal(UserData userData, string id) => File.Exists(Path.Combine(Folder(userData, id), "data.gz")) && Read(userData, id) is not null;

    /// <summary>Unpacks the original into <paramref name="folder"/> under the game's file name and returns the path. It must exist (<see cref="HasOriginal"/>).</summary>
    public static string ExtractOriginal(UserData userData, string id, string folder)
    {
        var kept = Read(userData, id) ?? throw new InvalidOperationException("The original data file of this delta project is missing. Open the project again from the game's own data file.");
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, kept.FileName);
        using var input = new GZipStream(File.OpenRead(Path.Combine(Folder(userData, id), "data.gz")), CompressionMode.Decompress);
        using var output = File.Create(target);
        input.CopyTo(output);
        return target;
    }

    /// <summary>The resources of a data file by project type. Types the library writes as one file (strings, variables, functions, options) are left out.</summary>
    public static ProjectNames NamesOf(GameMakerData data)
    {
        var names = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var type in ResourceTypes.All)
            foreach (var item in type.Items(data) ?? [])
            {
                if (item is null || RenameResourceCommand.ProjectTypes(item) is not { } projectTypes) continue;
                var name = ResourceTypes.NameOf(item);
                if (name.Length == 0) continue;
                foreach (var projectType in projectTypes.Where(t => !RenameResourceCommand.WholeFile.Contains(t)))
                {
                    if (!names.TryGetValue(projectType, out var set)) names[projectType] = set = new HashSet<string>(StringComparer.Ordinal);
                    set.Add(name);
                }
            }

        var result = new ProjectNames();
        foreach (var (type, set) in names) result[type] = set;
        return result;
    }

    /// <summary>
    /// The resources of the original that the model no longer has: they go on the project file, and building over the original removes them. Null when the
    /// original is not kept, so a write keeps the deletions the project file records.
    /// </summary>
    public static ProjectNames? Deleted(UserData userData, string id, GameMakerData current)
    {
        if (Read(userData, id) is not { } kept) return null;
        return Gone(kept.Names.Select(p => (p.Key, (IEnumerable<string>)p.Value)), NamesOf(current));
    }

    // The names of each type in was that now lacks.
    private static ProjectNames Gone(IEnumerable<(string Type, IEnumerable<string> Names)> was, ProjectNames now)
    {
        var result = new ProjectNames();
        foreach (var (type, names) in was)
        {
            var gone = names.Where(n => !now.TryGetValue(type, out var set) || !set.Contains(n)).ToHashSet(StringComparer.Ordinal);
            if (gone.Count > 0) result[type] = gone;
        }

        return result;
    }

    /// <summary>
    /// The resources that differ between the original and the model, by project type (added or changed ones; removed ones are <see cref="Deleted"/>).
    /// One whose pictures or audio could be read in neither file is left out: nothing tells it changed, and its export could not carry that content either.
    /// One that could be read in only one file is kept, so a change there is never lost.
    /// </summary>
    public static ProjectNames Changed(GameMakerData original, GameMakerData current, string? originalPath, string? currentPath, CancellationToken cancellationToken = default)
    {
        var names = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var item in DataDiff.Compare(original, current, originalPath, currentPath, cancellationToken).Items.Where(i => i.Kind != ChangeKind.Removed && !(i.Kind == ChangeKind.Unchecked && i.Unread is { Left: true, Right: true })))
        {
            if (ResourceTypes.Find(current, ResourceTypes.KeyOf(item.Type, item.Name)) is not { } found || RenameResourceCommand.ProjectTypes(found) is not { } types) continue;
            foreach (var type in types)
            {
                if (!names.TryGetValue(type, out var set)) names[type] = set = new HashSet<string>(StringComparer.Ordinal);
                if (!RenameResourceCommand.WholeFile.Contains(type)) set.Add(item.Name);
            }
        }

        // The lists the library writes as one file are compared whole; a type named with no names is rewritten in full.
        void Whole(string type, IEnumerable<string?> was, IEnumerable<string?> now)
        {
            if (!names.ContainsKey(type) && !was.SequenceEqual(now)) names[type] = new HashSet<string>(StringComparer.Ordinal);
        }

        Whole("Strings", original.Strings.Select(s => s?.Content), current.Strings.Select(s => s?.Content));
        Whole("Variables", original.Variables.Select(v => v?.Name?.Content), current.Variables.Select(v => v?.Name?.Content));
        Whole("Functions", original.Functions.Select(f => f?.Name?.Content), current.Functions.Select(f => f?.Name?.Content));
        var result = new ProjectNames();
        foreach (var (type, set) in names) result[type] = set;
        return result;
    }

    /// <summary>The original unpacked and read; disposing it frees the model and deletes the unpacked file.</summary>
    public static async Task<OriginalData> ReadOriginalAsync(UserData userData, string id, CancellationToken cancellationToken)
    {
        var scratch = Directory.CreateTempSubdirectory("g3mstudio-original-").FullName;
        try
        {
            var path = await Task.Run(() => ExtractOriginal(userData, id, scratch), cancellationToken);
            return new OriginalData(await GameMakerIO.ReadAsync(path, NoProgress.Instance, cancellationToken), path, scratch);
        }
        catch
        {
            CopyPackage.TryDelete(scratch);
            throw;
        }
    }

    /// <summary>
    /// What the model changed against the original. <paramref name="keepTypes"/> are the types the project folder has now: each gets an entry (empty when nothing
    /// of it differs any more), so a delta export replaces their folders instead of leaving old ones behind.
    /// </summary>
    public static ProjectNames Changed(GameMakerData original, GameMakerData current, IEnumerable<string> keepTypes, string? originalPath, string? currentPath, CancellationToken cancellationToken)
    {
        var changed = Changed(original, current, originalPath, currentPath, cancellationToken);
        foreach (var type in keepTypes) changed.TryAdd(type, new HashSet<string>(StringComparer.Ordinal));
        return changed;
    }

    /// <summary>The resources of <paramref name="original"/> that <paramref name="current"/> does not have, by project type.</summary>
    public static ProjectNames Missing(GameMakerData original, GameMakerData current) =>
        Gone(NamesOf(original).Select(p => (p.Key, (IEnumerable<string>)p.Value)), NamesOf(current));

    /// <summary>Records <paramref name="originalFile"/> as the project's base file, the file a delta project is built on. Nothing else is written.</summary>
    public static void RecordBase(GameMakerData data, string projectFolder, string name, string originalFile) =>
        G3MProjectService.Update(data, projectFolder, originalFile, new G3MProjectOptions { Name = name, Only = new ProjectNames() });
}

/// <summary>The game's own data file of a delta project, unpacked to a scratch folder and read; disposing frees both.</summary>
public sealed class OriginalData(GameMakerData data, string path, string scratch) : IDisposable
{
    public GameMakerData Data { get; } = data;

    /// <summary>The unpacked file, under the game's file name.</summary>
    public string Path { get; } = path;

    private bool _disposed;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Data.Dispose();
        CopyPackage.TryDelete(scratch);
    }
}
