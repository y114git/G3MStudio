using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using G3MLib.DataFile.Project;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Core.Projects;

public sealed record SnapshotUnit(string Path, string Type, string Hash, string? Name = null);

public sealed record SnapshotDeletion(string Type, string Name);

public sealed record Snapshot(string Id, DateTimeOffset Time, string Label, List<SnapshotUnit> Units,
    bool Named = false, List<SnapshotDeletion>? Deleted = null);

public sealed record SnapshotChange(string Path, SnapshotUnit? Before, SnapshotUnit? After, SnapshotDeletion? Deletion = null, bool DeletedAfter = false);

/// <summary>Local, content-addressed project history.</summary>
public sealed class SnapshotStore(string root)
{
    private static readonly JsonSerializerOptions ProjectJson = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private string ObjectDir(string hash) => Under(Path.Combine(root, "objects"), hash);
    private string ManifestFile(string id) => Path.Combine(root, "snapshots", id + ".json");

    public string ResourcePath(SnapshotUnit unit) => Under(ObjectDir(unit.Hash), Path.GetFileName(unit.Path));

    public Snapshot Create(G3MProject project, string label, DateTimeOffset now) =>
        Create(project.Directory, new("", now, label, Units(project)));

    internal Snapshot Create(string folder, Snapshot state)
    {
        foreach (var unit in state.Units)
        {
            var target = ResourcePath(unit);
            if (Exists(target)) continue;
            var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                SnapshotFiles.Copy(Under(folder, unit.Path), temp);
                Move(temp, target);
            }
            finally { Cleanup(temp); }
        }

        var snapshot = state with { Id = Guid.NewGuid().ToString("N") };
        Write(snapshot);
        return snapshot;
    }

    private static List<SnapshotUnit> Units(G3MProject project) =>
        [.. project.Resources.Select(r => new SnapshotUnit(r.Path, r.Type, r.Hash, r.Name))];

    private void Write(Snapshot snapshot)
    {
        var manifest = ManifestFile(snapshot.Id);
        Directory.CreateDirectory(Path.Combine(root, "snapshots"));
        var temp = manifest + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(snapshot));
            File.Move(temp, manifest, true);
        }
        finally { Cleanup(temp); }
    }

    public void Rename(Snapshot snapshot, string label)
    {
        if (!File.Exists(ManifestFile(snapshot.Id))) throw new FileNotFoundException();
        Write(snapshot with { Label = label, Named = snapshot.Named || label.Length > 0 });
    }

    public void Delete(Snapshot snapshot)
    {
        File.Delete(ManifestFile(snapshot.Id));
        CollectUnused();
    }

    public void Prune(int keep)
    {
        // Every manifest has to be read to find what is still in use, so a long history is trimmed once per tenth of its length, not at every sync.
        var dir = Path.Combine(root, "snapshots");
        if (keep <= 0 || !Directory.Exists(dir) || Directory.EnumerateFiles(dir, "*.json").Count() <= keep + keep / 10) return;
        var old = List().Where(s => !s.Named).Reverse().Skip(keep).ToList();
        foreach (var snapshot in old) File.Delete(ManifestFile(snapshot.Id));
        if (old.Count > 0) CollectUnused();
    }

    private void CollectUnused()
    {
        var all = List(out var damaged);
        var objects = Path.Combine(root, "objects");
        if (damaged.Count > 0 || !Directory.Exists(objects)) return;
        var used = all.SelectMany(x => x.Units).Select(u => u.Hash).ToHashSet(StringComparer.Ordinal);
        foreach (var dir in Directory.EnumerateDirectories(objects).Where(d => !used.Contains(Path.GetFileName(d))))
            SnapshotFiles.Delete(dir);
    }

    public long Bytes() => Directory.Exists(root)
        ? Directory.EnumerateDirectories(root).Where(d => Path.GetFileName(d) is "snapshots" or "objects")
            .SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories)).Sum(file => new FileInfo(file).Length)
        : 0;

    public IReadOnlyList<Snapshot> List() => List(out _);

    public IReadOnlyList<Snapshot> List(out IReadOnlyList<string> damaged) => ReadList(false, out damaged);

    public IReadOnlyList<Snapshot> ProjectSnapshots(out IReadOnlyList<string> damaged) => ReadList(true, out damaged);

    private IReadOnlyList<Snapshot> ReadList(bool projectPaths, out IReadOnlyList<string> damaged)
    {
        var dir = Path.Combine(root, "snapshots");
        // Snapshots of one project mostly hold the same resources, so each distinct one is checked and kept in memory once.
        var known = new ConcurrentDictionary<SnapshotUnit, SnapshotUnit>();
        var read = Directory.Exists(dir)
            ? Directory.EnumerateFiles(dir, "*.json").AsParallel().Select(file => (File: Path.GetFileName(file), Snapshot: ReadValid(file, projectPaths, known))).ToList()
            : [];
        damaged = [.. read.Where(r => r.Snapshot is null).Select(r => r.File).Order(StringComparer.Ordinal)];
        return [.. read.Select(r => r.Snapshot).OfType<Snapshot>().OrderBy(s => s.Time).ThenBy(s => s.Id, StringComparer.Ordinal)];
    }

    private static Snapshot? ReadValid(string file, bool projectPaths, ConcurrentDictionary<SnapshotUnit, SnapshotUnit> known)
    {
        if (SnapshotFiles.ReadManifest(file) is not { Label: not null, Units: not null } snapshot || snapshot.Id != Path.GetFileNameWithoutExtension(file) ||
            snapshot.Deleted?.All(d => d is not null && !string.IsNullOrEmpty(d.Name) && !string.IsNullOrEmpty(d.Type)) == false) return null;
        var paths = new HashSet<string>(PathRules.Comparer);
        foreach (ref var unit in CollectionsMarshal.AsSpan(snapshot.Units))
        {
            if (unit is null) return null;
            if (!known.TryGetValue(unit, out var same))
            {
                if (!SafePath(unit.Path) || !Segment(unit.Hash) || string.IsNullOrEmpty(unit.Type) || projectPaths && !IsResourcePath(unit)) return null;
                same = known.GetOrAdd(unit, unit);
            }
            if (!paths.Add(same.Path)) return null;
            unit = same;
        }
        return snapshot;
    }

    public static IReadOnlyList<string> Compare(Snapshot snapshot, G3MProject project) =>
        [.. Differences(snapshot, new("", default, "", Units(project))).Select(c => c.Path)];

    public static IReadOnlyList<SnapshotChange> Differences(Snapshot before, Snapshot after)
    {
        var changes = new List<SnapshotChange>();
        var rest = after.Units.ToDictionary(u => u.Path, PathRules.Comparer);
        foreach (var left in before.Units)
        {
            rest.Remove(left.Path, out var right);
            if (left.Hash != right?.Hash) changes.Add(new(left.Path, left, right));
        }
        changes.AddRange(rest.Values.Select(right => new SnapshotChange(right.Path, null, right)));
        changes.Sort((x, y) => string.CompareOrdinal(x.Path, y.Path));

        var deletedBefore = (before.Deleted ?? []).ToHashSet();
        var deletedAfter = (after.Deleted ?? []).ToHashSet();
        foreach (var item in deletedBefore.Union(deletedAfter).OrderBy(d => d.Type, StringComparer.Ordinal).ThenBy(d => d.Name, StringComparer.Ordinal))
        {
            if (deletedBefore.Contains(item) != deletedAfter.Contains(item))
                changes.Add(new($"{item.Type}/{item.Name}", null, null, item, deletedAfter.Contains(item)));
        }
        return changes;
    }

    public void Restore(Snapshot snapshot, string path, string projectFolder)
    {
        var unit = snapshot.Units.FirstOrDefault(u => u.Path == path) ?? throw new InvalidOperationException($"'{path}' is not in the snapshot.");
        Apply(projectFolder, [(Under(projectFolder, path), ResourcePath(unit), null)]);
    }

    internal static JsonObject ReadIndex(string projectFile) =>
        JsonNode.Parse(File.ReadAllText(projectFile), documentOptions: new() { CommentHandling = JsonCommentHandling.Skip })?.AsObject()
        ?? throw new InvalidDataException(projectFile);

    internal static List<SnapshotDeletion> ReadDeletions(JsonObject index) =>
        index["deleted"]?.Deserialize<List<SnapshotDeletion>>(ProjectJson) ?? [];

    internal void Restore(string projectFile, Snapshot current, IReadOnlyList<SnapshotChange> changes, bool delta)
    {
        var folder = Path.GetDirectoryName(projectFile) ?? throw new InvalidDataException(projectFile);
        var index = ReadIndex(projectFile);
        var resources = index["resources"]?.AsArray() ?? throw new InvalidDataException(projectFile);
        var entries = resources.OfType<JsonObject>().ToDictionary(r => r["id"]?["path"]?.GetValue<string>() ?? throw new InvalidDataException(projectFile), PathRules.Comparer);
        var deleted = ReadDeletions(index).ToHashSet();
        var files = new List<(string Target, string? Source, string? Text)>();
        foreach (var change in changes)
        {
            if (change.Deletion is { } deletion)
            {
                if (change.DeletedAfter) deleted.Remove(deletion);
                else deleted.Add(deletion);
                continue;
            }

            if (entries.TryGetValue(change.Path, out var entry)) resources.Remove(entry);
            if (change.Before is { } unit)
            {
                var name = unit.Name ?? entry?["id"]?["name"]?.GetValue<string>() ?? Path.GetFileNameWithoutExtension(unit.Path);
                deleted.Remove(new(unit.Type, name));
                // Build must import the restored unit even when the current data file verifies as the base.
                resources.Add(new JsonObject { ["id"] = new JsonObject { ["name"] = name, ["path"] = unit.Path }, ["type"] = unit.Type, ["hash"] = "" });
            }
            else if (!delta && change.After is { } removed)
            {
                deleted.Add(new(removed.Type, removed.Name ?? Path.GetFileNameWithoutExtension(removed.Path)));
            }
            files.Add((Under(folder, change.Path), change.Before is { } restored ? ResourcePath(restored) : null, null));
        }
        index["deleted"] = JsonSerializer.SerializeToNode(deleted, ProjectJson);
        index["snapshotRestorePending"] = true;
        files.Add((projectFile, null, index.ToJsonString(ProjectJson) + "\n"));
        Create(folder, current);
        Apply(folder, files);
    }

    // Stage every copy before the first move. Backups stay on this volume until all moves succeed.
    private static void Apply(string folder, List<(string Target, string? Source, string? Text)> files)
    {
        var staging = Path.Combine(folder, ".snapshot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var moved = new List<(string Target, string Backup, bool Replaced)>();
        var created = new Stack<string>();
        var keepBackups = false;
        try
        {
            for (var i = 0; i < files.Count; i++)
            {
                var fresh = Path.Combine(staging, i + ".new");
                if (files[i].Source is { } source) SnapshotFiles.Copy(source, fresh);
                else if (files[i].Text is { } text) File.WriteAllText(fresh, text);
            }

            for (var i = 0; i < files.Count; i++)
            {
                var target = files[i].Target;
                var backup = Path.Combine(staging, i + ".old");
                var fresh = Path.Combine(staging, i + ".new");
                if (Exists(target)) Move(target, backup);
                moved.Add((target, backup, false));
                if (!Exists(fresh)) continue;
                MakeParents(Path.GetDirectoryName(target), created);
                Move(fresh, target);
                moved[^1] = (target, backup, true);
            }
        }
        catch
        {
            keepBackups = true;
            foreach (var (target, backup, replaced) in Enumerable.Reverse(moved))
            {
                if (replaced) SnapshotFiles.Delete(target);
                if (Exists(backup)) Move(backup, target);
            }
            foreach (var dir in created) Directory.Delete(dir);
            keepBackups = false;
            throw;
        }
        finally
        {
            if (!keepBackups) Cleanup(staging);
        }
    }

    private static void MakeParents(string? folder, Stack<string> created)
    {
        if (folder is null || Directory.Exists(folder)) return;
        MakeParents(Path.GetDirectoryName(folder), created);
        Directory.CreateDirectory(folder);
        created.Push(folder);
    }

    internal static string Under(string folder, string path)
    {
        if (!SafePath(path)) throw new InvalidDataException(path);
        foreach (var part in path.Split('/'))
        {
            folder = Path.Combine(folder, part);
            if (Exists(folder) && (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException(folder);
        }
        return folder;
    }

    private static bool IsResourcePath(SnapshotUnit unit)
    {
        var slash = unit.Path.LastIndexOf('/');
        return slash > 0 && G3MProjectService.ResourceFolders.Contains((unit.Type, unit.Path[..slash]));
    }

    private static bool SafePath(string path) => !string.IsNullOrEmpty(path) && path.Split('/').All(Segment);
    private static readonly SearchValues<char> InvalidChars = SearchValues.Create(Path.GetInvalidFileNameChars());

    private static bool Segment(string name) => !string.IsNullOrEmpty(name) && name is not ("." or "..") &&
        name.AsSpan().IndexOfAny(InvalidChars) < 0 && name.IndexOfAny(['\\', ':', '/']) < 0 &&
        (!OperatingSystem.IsWindows() || name[^1] is not ('.' or ' '));

    private static bool Exists(string path) => Directory.Exists(path) || File.Exists(path);

    private static void Move(string source, string target)
    {
        if (Directory.Exists(source)) Directory.Move(source, target);
        else File.Move(source, target);
    }

    private static void Cleanup(string path)
    {
        try { SnapshotFiles.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
