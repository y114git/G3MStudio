using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using G3MStudio.Core.Localization;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Core.Projects;

/// <summary><see cref="Type"/> is a type of the project format, or for an edit a project cannot hold the list it is in; "Data" stands for anything in the data file.</summary>
public sealed record UtmtAsset(string Type, string Name)
{
    private static readonly Dictionary<string, string> Keys = new()
    {
        ["GameObject"] = "objects",
        ["Path"] = "paths",
        ["Code"] = "code",
        ["Script"] = "scripts",
        ["Sound"] = "sounds",
        ["Room"] = "rooms",
        ["Background"] = "tileSets",
        ["Sprite"] = "sprites",
        ["Sequence"] = "sequences",
        ["AnimationCurve"] = "animationCurves",
        ["Font"] = "fonts",
        ["Shader"] = "shaders",
        ["ParticleSystem"] = "particleSystems",
        ["Timelines"] = "timelines",
        ["Extensions"] = "extensions",
        ["GeneralInfo"] = "general",
        ["Options"] = "general",
    };

    /// <summary>The Explorer's key of the type.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string TypeKey => Keys.GetValueOrDefault(Type, "data");

    /// <summary>The asset of an entry of the Explorer, or null when a project has no files for its type.</summary>
    public static UtmtAsset? Of(string typeKey, string name) =>
        Keys.FirstOrDefault(k => k.Value == typeKey).Key is { } type && type != "ParticleSystem" && Enum.IsDefined(typeof(G3MLib.DataFile.Project.SerializableAssetType), type) ? new(type, name) : null;
}

internal sealed record UtmtFile(UtmtAsset Asset, string Path, int Order, string[] Files);

internal sealed class UtmtFolder
{
    internal static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    // File paths are relative to the project folder.
    public Dictionary<string, string> Hashes { get; } = new(PathRules.Comparer);
    public List<UtmtFile> Assets { get; } = [];
    public List<string> Scripts { get; } = [];
    public HashSet<string> Protected { get; } = new(PathRules.Comparer);

    /// <summary>The project has files of its own to put beside the data file, or patches.</summary>
    public bool WritesFiles { get; private set; }

    private HashSet<string> _excluded = [];

    public bool Excludes(string relative) => _excluded.Contains(relative.Split(Path.DirectorySeparatorChar)[0]);

    /// <summary>What a yes to the project's scripts covers: their names and content. Null when there are none.</summary>
    public string? Consent => Scripts.Count == 0 ? null : Hash(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(Scripts.Select(s => new[] { s, Hashes[s] }))));

    internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    // Editors and Git work in the folder too: looking at a file must not make their save fail. A file read half written is read again, as its stamp changes when it is done.
    private static FileStream OpenShared(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    internal static string? HashOf(string path)
    {
        if (!File.Exists(path)) return null;
        using var stream = OpenShared(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal static string Parent(string path) => Path.GetDirectoryName(path) ?? throw Unsafe(path);

    internal static InvalidOperationException Unsafe(string path) => new(Localizer.Current.Format("utmtText.unsafePath", ("path", path)));

    // A link inside the project could lead a write out of it. The project folder itself may be one.
    private static void CheckLinks(string folder, string path)
    {
        for (var p = path; p is not null && p.Length > folder.Length; p = Path.GetDirectoryName(p))
        {
            if (string.Equals(Path.GetFileName(p), ".git", StringComparison.OrdinalIgnoreCase)) throw Unsafe(path);
            try
            {
                if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0 && new FileInfo(p).LinkTarget is not null) throw Unsafe(path);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
        }
    }

    // What every path in the folder starts with. A drive root already ends in a separator.
    internal static string Prefix(string folder) => Path.TrimEndingDirectorySeparator(folder) is var trimmed && Path.EndsInDirectorySeparator(trimmed) ? trimmed : trimmed + Path.DirectorySeparatorChar;

    internal static string Under(string folder, string relative)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var path = Path.GetFullPath(relative, folder);
        if (Path.IsPathRooted(relative) || OperatingSystem.IsWindows() && relative.Contains(':', StringComparison.Ordinal) || !path.StartsWith(Prefix(folder), PathRules.Comparison)) throw Unsafe(relative);
        CheckLinks(folder, path);
        return path;
    }

    /// <summary>Tells whether the folder may have changed since it was last read, without reading its files.</summary>
    internal static string Stamp(string folder)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Add(new DirectoryInfo(folder));
        return Convert.ToHexString(hash.GetHashAndReset());

        void Add(DirectoryInfo dir)
        {
            foreach (var entry in dir.EnumerateFileSystemInfos())
            {
                if (entry is DirectoryInfo child)
                {
                    if (child.Name != ".git" && child.LinkTarget is null) Add(child);
                }
                else if (entry is FileInfo file) hash.AppendData(Encoding.UTF8.GetBytes($"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}\n"));
            }
        }
    }

    /// <summary>The files the import of the project reads, and the assets among them. Throws <see cref="InvalidOperationException"/> naming the file that is not as it should be.</summary>
    public static UtmtFolder Read(string main)
    {
        var folder = Path.TrimEndingDirectorySeparator(Parent(Path.GetFullPath(main)));
        var result = new UtmtFolder();
        result.ReadOptions(folder, main, [], out var excluded);
        result._excluded = excluded;
        var general = Path.Combine(folder, "general-info-options.json");
        if (File.Exists(general)) result.Add(folder, general, true);
        var owned = new HashSet<string>(PathRules.Comparer);
        var known = new Dictionary<UtmtAsset, string>();
        foreach (var dir in new DirectoryInfo(folder).EnumerateDirectories())
        {
            if (dir.Name.StartsWith('.') || excluded.Contains(dir.Name) || (dir.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
            foreach (var file in Walk(folder, dir.FullName))
            {
                var json = string.Equals(Path.GetExtension(file), ".json", PathRules.Comparison);
                if (!json && (!string.Equals(Path.GetExtension(file), ".gml", PathRules.Comparison) || File.Exists(Path.ChangeExtension(file, ".json")))) continue;
                var asset = result.ReadAsset(folder, file, json);
                // UndertaleModTool writes a second file when the folder got an asset of that name after it read the project, and then neither program can build it.
                if (!known.TryAdd(asset.Asset, asset.Path)) throw new InvalidOperationException(Localizer.Current.Format("utmtText.twice", ("name", asset.Asset.Name), ("first", known[asset.Asset]), ("second", asset.Path)));
                if (asset.Files.Any(f => !owned.Add(f))) throw Unsafe(file);
                result.Assets.Add(asset);
            }
        }

        return result;
    }

    /// <summary>The scripts the project and its sub-projects run, and the hash a yes to them covers.</summary>
    internal static (IReadOnlyList<string> Names, string? Consent) ScriptsOf(string main)
    {
        var result = new UtmtFolder();
        result.ReadOptions(Path.TrimEndingDirectorySeparator(Parent(Path.GetFullPath(main))), main, [], out _, true);
        return (result.Scripts, result.Consent);
    }

    /// <summary>
    /// Opens the scripts and the project files that name them into <paramref name="held"/>, so they cannot change while they run, and throws unless they are the ones
    /// <paramref name="consent"/> covers.
    /// </summary>
    internal static void HoldScripts(string main, string? consent, List<FileStream> held)
    {
        var folder = Path.TrimEndingDirectorySeparator(Parent(Path.GetFullPath(main)));
        var files = Scripted();
        foreach (var file in files.Protected) held.Add(new FileStream(Under(folder, file), FileMode.Open, FileAccess.Read, FileShare.Read));
        if (consent is null || Scripted() is var now && (now.Consent != consent || !now.Protected.SetEquals(files.Protected))) throw new InvalidOperationException(Localizer.Current["utmtText.consent"]);

        UtmtFolder Scripted()
        {
            var read = new UtmtFolder();
            read.ReadOptions(folder, main, [], out _, true);
            return read;
        }
    }

    // Sub-projects do not touch the data file that is open, but their files and scripts belong to the project.
    private void ReadOptions(string folder, string main, HashSet<string> seen, out HashSet<string> excluded, bool scriptsOnly = false)
    {
        if (!seen.Add(Path.GetFullPath(main)) || !File.Exists(main)) throw Unsafe(main);
        var own = Parent(main);
        var options = Parse(main);
        WritesFiles |= Items("Patches").Concat(Items("ExternalFiles")).Concat(Items("FileCopies")).Concat(Items("FileDeletes")).Any();
        Add(folder, main, true);
        foreach (var script in Items("PreImportScripts")) AddScript(script);
        foreach (var sub in Items("SubProjects")) ReadOptions(folder, Under(own, Text(sub, main)), seen, out _, scriptsOnly);
        foreach (var script in Items("PreAssetImportScripts").Concat(Items("PostImportScripts"))) AddScript(script);
        excluded = [.. Items("ExcludeDirectories").Select(n => Text(n, main))];
        if (scriptsOnly) return;
        foreach (var patch in Items("Patches")) Add(folder, Under(own, Text((patch as JsonObject)?["PatchPath"], main)), true);
        foreach (var item in Items("ExternalFiles"))
        {
            var source = Under(own, Text(item is JsonObject pair ? pair["Source"] : item, main));
            foreach (var file in Directory.Exists(source) ? Walk(folder, source) : [source]) Add(folder, file, true);
        }

        IEnumerable<JsonNode?> Items(string key) => options[key] switch { null => [], JsonArray array => array, _ => throw Unsafe(main) };
        void AddScript(JsonNode? script) => Scripts.Add(Add(folder, Under(own, Text(script, main)), true));
    }

    private static readonly string[] AudioTypes = [".wav", ".ogg", ".mp3"];

    private UtmtFile ReadAsset(string folder, string file, bool json)
    {
        const string code = "Code";
        var meta = json ? Parse(file) : null;
        var type = meta is null ? code : Text(meta["$type"], file);
        var name = meta?["DataName"] is { } dataName ? Text(dataName, file) : Path.GetFileNameWithoutExtension(file);
        var stem = Path.ChangeExtension(file, null);
        var dir = Parent(file);
        List<string> files = [Add(folder, file)];
        if (type == code && json) files.Add(Add(folder, stem + ".gml"));
        if (type is "Background" or "Font") Include(stem + ".png");
        if (type == "Sprite")
        {
            Frames("TextureCount", ".png");
            Frames("MaskCount", ".mask.png");
        }

        if (type == "Sound" && AudioTypes.FirstOrDefault(e => File.Exists(stem + e)) is { } audio) Include(stem + audio);
        if (type == "Shader")
        {
            foreach (var prefix in new[] { "GLSL_ES", "GLSL", "HLSL9" })
                foreach (var suffix in new[] { "_Fragment.txt", "_Vertex.txt" }) Include(Path.Combine(dir, prefix + suffix));
            foreach (var prefix in new[] { "HLSL11", "PSSL", "Cg_PSVita", "Cg_PS3" })
                foreach (var suffix in new[] { "_VertexData.bin", "_PixelData.bin" }) Include(Path.Combine(dir, prefix + suffix));
        }

        return new(new(type, name), files[0], Number("OverrideOrder"), [.. files]);

        int Number(string key) => meta?[key] switch { null => 0, JsonValue v when v.TryGetValue(out int n) => n, _ => throw Unsafe(file) };

        void Include(string path)
        {
            if (File.Exists(path)) files.Add(Add(folder, path));
        }

        void Frames(string key, string suffix)
        {
            for (var i = 0; i < Number(key); i++) files.Add(Add(folder, stem + "_" + i + suffix));
        }
    }

    private string Add(string folder, string path, bool protect = false)
    {
        CheckLinks(folder, path);
        var relative = Path.GetRelativePath(folder, path);
        if (protect) Protected.Add(relative);
        Hashes[relative] = HashOf(path) ?? throw Unsafe(path);
        return relative;
    }

    private static IEnumerable<string> Walk(string folder, string path)
    {
        CheckLinks(folder, path);
        foreach (var file in Directory.EnumerateFiles(path)) yield return file;
        foreach (var child in Directory.EnumerateDirectories(path))
            foreach (var file in Walk(folder, child)) yield return file;
    }

    private static JsonObject Parse(string file)
    {
        try
        {
            using var reader = new StreamReader(OpenShared(file));
            return JsonNode.Parse(reader.ReadToEnd(), documentOptions: Lenient) as JsonObject ?? throw Unsafe(file);
        }
        catch (JsonException)
        {
            throw Unsafe(file);
        }
    }

    private static string Text(JsonNode? node, string file) => node is JsonValue value && value.TryGetValue(out string? text) ? text : throw Unsafe(file);

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, NewLine = "\n", Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal static Dictionary<string, byte[]?>? Map(string root, string stage, UtmtFile? old, UtmtFile? fresh, string? source)
    {
        Dictionary<string, byte[]?> changes = new(PathRules.Comparer);
        foreach (var path in old?.Files ?? []) changes.Add(path, null);
        if (fresh is null) return changes;
        var target = old?.Path ?? fresh.Path;
        var stem = Path.ChangeExtension(target, null);
        var name = Path.GetFileNameWithoutExtension(fresh.Path);
        foreach (var file in fresh.Files)
        {
            var path = Path.Combine(stage, file);
            var ext = Path.GetExtension(file);
            var relative = fresh.Asset.Type == "Shader" && file != fresh.Path
                ? Path.Combine(Parent(target), Path.GetFileName(file))
                : stem + Path.GetFileName(file)[name.Length..];
            if (ext == ".json")
            {
                var meta = JsonNode.Parse(File.ReadAllText(path))?.AsObject() ?? throw Unsafe(relative);
                if (Unsupported(meta)) return null;
                WriteMeta(meta, relative);
            }
            else if (ext == ".gml") changes[relative] = Encoding.UTF8.GetBytes(source ?? throw Unsafe(relative));
            else if (ext == ".txt") changes[relative] = Format(relative, File.ReadAllText(path));
            else changes[relative] = File.ReadAllBytes(path);
        }
        if (fresh.Asset.Type == "Code" && old is not null && old.Path.EndsWith(".json", PathRules.Comparison) && fresh.Path.EndsWith(".gml", PathRules.Comparison))
            WriteMeta(new JsonObject { ["$type"] = "Code", ["WeirdLocalFlag"] = false }, old.Path);
        return changes;

        void WriteMeta(JsonObject meta, string path)
        {
            meta["DataName"] = Path.GetFileNameWithoutExtension(path) == fresh.Asset.Name ? null : fresh.Asset.Name;
            if (old is { Order: not 0 }) meta["OverrideOrder"] = old.Order;
            changes[path] = Format(path, meta.ToJsonString(Indented));
        }

        byte[] Format(string path, string text)
        {
            var existing = Under(root, path);
            if (!File.Exists(existing)) return Encoding.UTF8.GetBytes(text);
            var bytes = File.ReadAllBytes(existing);
            var previous = Encoding.UTF8.GetString(bytes);
            var newline = previous.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var formatted = text.TrimEnd('\r', '\n').ReplaceLineEndings(newline);
            if (previous.EndsWith('\n')) formatted += newline;
            if (bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)) formatted = "\uFEFF" + formatted;
            return Encoding.UTF8.GetBytes(formatted);
        }

        static bool Unsupported(JsonNode? node) => node switch
        {
            JsonObject obj => obj["$type"]?.ToString() is "ParticleSystem" or "IntKeyframes" || obj.Any(p => p.Key == "IntKeyframes" || Unsupported(p.Value)),
            JsonArray array => array.Any(Unsupported),
            _ => false
        };
    }

    /// <summary>
    /// Writes the changes (null: removed) and then runs <paramref name="commit"/>; when anything fails the folder is put back. Each replaced file must still have the hash
    /// in <paramref name="expected"/> and is kept in <paramref name="history"/>, which holds the last 20 writes.
    /// </summary>
    internal static void Publish(string folder, string history, Dictionary<string, byte[]?> changes, Dictionary<string, string> expected, Action commit)
    {
        var backup = Path.Combine(history, DateTime.UtcNow.Ticks.ToString("D20", System.Globalization.CultureInfo.InvariantCulture));
        var applied = new Stack<(string Target, string? Kept)>();
        var created = new Stack<string>();
        try
        {
            foreach (var (relative, content) in changes)
            {
                var target = Under(folder, relative);
                string? kept = null;
                if (File.Exists(target))
                {
                    if ((File.GetAttributes(target) & FileAttributes.ReadOnly) != 0) throw new UnauthorizedAccessException(Localizer.Current.Format("utmtText.unsafePath", ("path", target)));
                    kept = Path.Combine(backup, relative);
                    Directory.CreateDirectory(Parent(kept));
                    File.Copy(target, kept);
                }

                if ((kept is null ? null : HashOf(kept)) != expected.GetValueOrDefault(relative)) throw new IOException(Localizer.Current["utmtText.conflict"]);
                if (content is null)
                {
                    if (kept is null) continue;
                    File.Delete(target);
                    applied.Push((target, kept));
                    continue;
                }

                var missing = new Stack<string>();
                for (var p = Parent(target); !Directory.Exists(p); p = Parent(p)) missing.Push(p);
                foreach (var path in missing)
                {
                    Directory.CreateDirectory(path);
                    created.Push(path);
                }

                Replace(target, temp => temp.Write(content));
                applied.Push((target, kept)); // after the write: only what was changed is put back
            }

            commit();
        }
        catch
        {
            foreach (var (target, kept) in applied)
                if (kept is null) File.Delete(target);
                else Replace(target, temp =>
                {
                    using var old = File.OpenRead(kept);
                    old.CopyTo(temp);
                });
            foreach (var dir in created)
                if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            CopyPackage.TryDelete(backup);
            throw;
        }

        if (Directory.Exists(history))
            foreach (var dir in Directory.EnumerateDirectories(history).OrderDescending(StringComparer.Ordinal).Skip(20)) CopyPackage.TryDelete(dir);

        static void Replace(string target, Action<Stream> write)
        {
            var temp = Path.Combine(Parent(target), $"{Guid.NewGuid():N}.tmp");
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew)) write(stream);
                File.Move(temp, target, true);
            }
            finally { File.Delete(temp); }
        }
    }
}
