using G3MLib.DataFile;
using G3MLib.Modding.Internal;
using G3MLib.Modding.Resources;

namespace G3MStudio.Core.Workspace;

/// <summary>
/// Export and import of resources to and from files, on the library's batch services: one result per item, progress per item, cancellation
/// that removes what a run added. An Explorer type key (<c>sprites</c>) maps to the folders the library writes (<c>Sprites</c>).
/// </summary>
/// <summary>A data model with the path of its file, which sound export needs to find the audio group files.</summary>
internal readonly record struct ExportSource(GameMakerData Data, string DataPath);

public static class ResourceTransfer
{
    // Folders of the library's resource layout that belong to an Explorer type. Data-only types (strings, variables) have none.
    internal static readonly Dictionary<string, string[]> Folders = new()
    {
        ["sprites"] = ["Sprites"],
        ["tileSets"] = ["Backgrounds", "Tilesets"],
        ["sounds"] = ["Sounds"],
        ["paths"] = ["Paths"],
        ["scripts"] = ["Scripts"],
        ["shaders"] = ["Shaders"],
        ["fonts"] = ["Fonts"],
        ["timelines"] = ["Timelines"],
        ["objects"] = ["GameObjects"],
        ["rooms"] = ["Rooms"],
        ["extensions"] = ["Extensions"],
        ["sequences"] = ["Sequences"],
        ["animationCurves"] = ["AnimationCurves"],
        ["particleSystems"] = ["ParticleSystems", "ParticleSystemEmitters"],
        ["code"] = ["CodeEntries"],
        ["general"] = ["GeneralInfo", "Options"],
    };

    /// <summary>True when the type can be exported (and imported) as files.</summary>
    public static bool Supports(string typeKey) => Folders.ContainsKey(typeKey);

    /// <summary>
    /// Writes the named entries of a type (all of them when <paramref name="names"/> is null) under <paramref name="directory"/>.
    /// Runs off the calling thread under the model's read lock.
    /// </summary>
    public static Task<IReadOnlyList<ItemResult>> ExportAsync(Workspace workspace, string directory, string typeKey, ISet<string>? names, IProgress<BatchProgress>? progress, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            if (!Folders.TryGetValue(typeKey, out var folders)) throw new ArgumentException($"'{typeKey}' cannot be exported as files.", nameof(typeKey));
            var results = new List<ItemResult>();
            using (workspace.Lock.Read())
                foreach (var folder in folders) results.AddRange(ExportFolder(new ExportSource(workspace.Data, workspace.Path), directory, folder, names, progress, cancellationToken));
            return (IReadOnlyList<ItemResult>)results;
        }, cancellationToken);

    /// <summary>Everything the data file holds as files, type by type, one progress stream.</summary>
    public static async Task<IReadOnlyList<ItemResult>> ExportAllAsync(Workspace workspace, string directory, IProgress<BatchProgress>? progress, CancellationToken cancellationToken)
    {
        var results = new List<ItemResult>();
        var types = Folders.Keys.ToList();
        for (var i = 0; i < types.Count; i++)
        {
            // Progress posts its reports, so they can run after the loop moved on: each step keeps its own index and type.
            var (index, type) = (i, types[i]);
            var step = new Progress<BatchProgress>(p => progress?.Report(new BatchProgress(index, types.Count, $"{type}: {p.Item}")));
            results.AddRange(await ExportAsync(workspace, directory, types[i], null, step, cancellationToken));
        }

        progress?.Report(new BatchProgress(types.Count, types.Count, ""));
        return results;
    }

    internal static IReadOnlyList<ItemResult> ExportFolder(ExportSource source, string dir, string folder, ISet<string>? names, IProgress<BatchProgress>? progress, CancellationToken ct)
    {
        var (data, dataPath) = source;
        return folder switch
        {
            "Sprites" => ResourceExportService.ExportSprites(data, dir, names, progress, ct),
            "Backgrounds" => ResourceExportService.ExportBackgrounds(data, dir, names, progress, ct),
            "Tilesets" => ResourceExportService.ExportTilesets(data, dir, names, progress, ct),
            "Sounds" => ResourceExportService.ExportSounds(data, dir, dataPath, names, progress, ct),
            "Paths" => ResourceExportService.ExportPaths(data, dir, names, progress, ct),
            "Scripts" => ResourceExportService.ExportScripts(data, dir, names, progress, ct),
            "Shaders" => ResourceExportService.ExportShaders(data, dir, names, progress, ct),
            "Fonts" => ResourceExportService.ExportFonts(data, dir, names, progress, ct),
            "Timelines" => ResourceExportService.ExportTimelines(data, dir, names, progress, ct),
            "GameObjects" => ResourceExportService.ExportGameObjects(data, dir, names, progress, ct),
            "Rooms" => ResourceExportService.ExportRooms(data, dir, names, progress, ct),
            "Extensions" => ResourceExportService.ExportExtensions(data, dir, progress, ct),
            "Sequences" => ResourceExportService.ExportSequences(data, dir, names, progress, ct),
            "AnimationCurves" => ResourceExportService.ExportAnimationCurves(data, dir, names, progress, ct),
            "ParticleSystems" => ResourceExportService.ExportParticleSystems(data, dir, names, progress, ct),
            "ParticleSystemEmitters" => ResourceExportService.ExportParticleSystemEmitters(data, dir, names, progress, ct),
            "CodeEntries" when names is null => ResourceExportService.ExportCodeEntries(data, dir, progress, ct),
            "CodeEntries" => ResourceExportService.ExportCodeEntriesSelective(data, dir, names, progress, ct),
            "GeneralInfo" => ResourceExportService.ExportGeneralInfo(data, dir, progress, ct),
            "Options" => ResourceExportService.ExportOptions(data, dir, progress, ct),
            _ => throw new ArgumentException($"Unknown folder '{folder}'.", nameof(folder)),
        };
    }

    /// <summary>
    /// Unpacks and checks a ZIP made by Export as Package without touching the workspace. The ZIP is untrusted: only the known resource folders and items
    /// with safe names pass. The folder is then imported like any exported folder (see <see cref="ResourceImport"/>).
    /// </summary>
    public static void UnpackPackage(string zipPath, string scratch)
    {
        CopyPackage.Unzip(zipPath, scratch);
        var found = false;
        foreach (var folder in Directory.EnumerateDirectories(scratch))
        {
            var name = Path.GetFileName(folder);
            if (name != "CodeEntries" && !ResourceTypeRegistry.ImportOrder.Contains(name)) throw new InvalidDataException($"The package holds an unknown folder '{name}'.");
            var items = Directory.EnumerateDirectories(folder).Select(Path.GetFileName).OfType<string>().ToList();
            if (items.FirstOrDefault(i => !CopyPackage.IsSafeName(i)) is { } bad) throw new InvalidDataException($"The package holds an item with the unusable name '{bad}'.");
            found |= items.Count > 0;
        }

        if (!found) throw new InvalidDataException("The package holds no resources.");
    }
}
