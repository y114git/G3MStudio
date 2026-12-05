using System.Globalization;
using System.Text.Json;
using G3MStudio.Core.Localization;
using G3MLib.DataFile;
using G3MLib.DataFile.Interop;

namespace G3MStudio.Core.Workspace;

/// <summary>GameMaker IDE assets (.yy) as one more source of the import scan: a single .yy file or a project folder (sprites, sounds, scripts, objects, rooms).</summary>
public static partial class ResourceImport
{
    private static readonly Dictionary<string, string> YyTypes = new(StringComparer.Ordinal)
    {
        ["GMSprite"] = "sprites",
        ["GMSound"] = "sounds",
        ["GMScript"] = "scripts",
        ["GMObject"] = "objects",
        ["GMRoom"] = "rooms",
    };

    // The room layer kinds the library reads; any other kind is left out.
    private static readonly HashSet<string> YyRoomLayers = new(["GMRInstanceLayer", "GMRBackgroundLayer", "GMRTileLayer", "GMRAssetLayer", "GMREffectLayer", "GMRPathLayer"], StringComparer.Ordinal);

    // A project keeps its assets at depth 2 (sprites/name/name.yy); one more level covers a folder that holds the project folder.
    private static IEnumerable<string> YyFilesIn(string folder)
    {
        try
        {
            return Directory.EnumerateFiles(folder, "*.yy", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool ScanYyFolder(GameMakerData data, string folder, List<ImportItem> items, List<string> ignored)
    {
        var files = YyFilesIn(folder).ToList();
        if (files.Count == 0) return false;
        ScanYy(data, files, items, ignored);
        return true;
    }

    private static void ScanYy(GameMakerData data, List<string> files, List<ImportItem> items, List<string> ignored)
    {
        var others = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var file in files.Distinct(StringComparer.Ordinal))
        {
            JsonElement root;
            try
            {
                root = YyFile.Parse(file);
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
            {
                ignored.Add(Localizer.Current.Format("importText.yyUnreadable", ("file", Path.GetFileName(file)), ("reason", e.Message.Split('\n')[0].Trim())));
                continue;
            }

            var kind = Text(root, "resourceType") ?? "";
            if (!YyTypes.TryGetValue(kind, out var type))
            {
                // Folders and project options are no assets; everything else is a resource type the library cannot read.
                if (kind.StartsWith("GM", StringComparison.Ordinal) && kind is not "GMFolder" && !kind.Contains("Options", StringComparison.Ordinal))
                    others[kind[2..]] = others.GetValueOrDefault(kind[2..]) + 1;
                else if (kind.Length == 0) ignored.Add(Localizer.Current.Format("importText.yyNotAsset", ("file", Path.GetFileName(file))));
                continue;
            }

            items.Add(YyItem(data, file, root, type));
        }

        foreach (var (kind, count) in others) ignored.Add(Localizer.Current.Format("importText.yyOthers", ("count", count), ("kind", kind)));
    }

    private static ImportItem YyItem(GameMakerData data, string file, JsonElement root, string type)
    {
        var name = Text(root, "name") ?? "";
        var folder = Path.GetDirectoryName(file) ?? throw new ArgumentException("The .yy file has no folder.", nameof(file));
        var item = new ImportItem(type, name, ImportParts.Properties, CopyPlanner.Exists(data, type, name)) { Yy = file };
        if (!CopyPackage.IsSafeName(name)) return item with { Refusal = Localizer.Current.Format("importText.badFileName", ("name", name)) };
        switch (type)
        {
            case "sprites":
                var frames = root.TryGetProperty("frames", out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Select(f => Text(f, "name") ?? "").ToList() : [];
                if (frames.Count == 0) return item with { Refusal = Localizer.Current.Format("importText.yyNoFrames", ("name", name)) };
                var pictures = frames.Select(f => Path.Combine(folder, f + ".png")).ToList();
                if (pictures.FirstOrDefault(p => !File.Exists(p)) is { } missing) return item with { Refusal = Localizer.Current.Format("importText.yyPictureMissing", ("file", Path.GetFileName(missing)), ("yy", Path.GetFileName(file))) };
                item = WithPictures(item with { Parts = ImportParts.Properties | ImportParts.Pictures }, [.. pictures.Select((p, i) => (p, i))]);
                break;
            case "sounds":
                var audio = Text(root, "soundFile") is { Length: > 0 } sound ? Path.Combine(folder, sound) : null;
                if (audio is null || !File.Exists(audio)) return item with { Refusal = Localizer.Current.Format("importText.yyAudioMissing", ("name", name), ("yy", Path.GetFileName(file))) };
                item = item with { Audio = audio, Parts = ImportParts.Properties | ImportParts.Audio };
                break;
            case "scripts":
                item = !File.Exists(Path.Combine(folder, name + ".gml")) ? item with { Refusal = Localizer.Current.Format("importText.yyGmlMissing", ("name", name), ("yy", Path.GetFileName(file))) } : item with { Parts = ImportParts.Code };
                break;
            case "rooms":
                var layers = root.TryGetProperty("layers", out var all) && all.ValueKind == JsonValueKind.Array ? all.EnumerateArray().Where(l => !YyRoomLayers.Contains(Text(l, "resourceType") ?? "")).Select(l => Text(l, "name") ?? "?").ToList() : [];
                if (layers.Count > 0) item = item with { Note = Localizer.Current.Format("importText.yyLayersLeftOut", ("layers", string.Join(", ", layers.Take(5)) + (layers.Count > 5 ? $" ... +{layers.Count - 5}" : ""))) };
                break;
        }

        return Settle(data, item);
    }

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int Number(JsonElement e, string name, int fallback = 0) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? (int)v.GetDouble() : fallback;

    // The settings of a sprite the frame commands do not set: the box, its mode and the origin. With compare, values the sprite already has are left alone.
    private static void YySpriteSettings(GameMakerData data, ImportItem item, string name, bool compare, List<EditCommand> commands)
    {
        var root = YyFile.Parse(item.Yy ?? throw new ArgumentException("The item has no .yy file.", nameof(item)));
        var sprite = compare ? data.Sprites.FirstOrDefault(s => s?.Name?.Content == name) : null;
        void Set(string path, int value, long? current)
        {
            if (current != value) commands.Add(new SetPropertyCommand("sprites", name, path, value.ToString(CultureInfo.InvariantCulture)));
        }

        Set("MarginLeft", Number(root, "bbox_left"), sprite?.MarginLeft);
        Set("MarginRight", Number(root, "bbox_right"), sprite?.MarginRight);
        Set("MarginTop", Number(root, "bbox_top"), sprite?.MarginTop);
        Set("MarginBottom", Number(root, "bbox_bottom"), sprite?.MarginBottom);
        commands.Add(new RecalcMaskCommand(name, onlyMisfits: true)); // the masks were built for the old box, which sizes them in 2024.6+ files
        Set("BBoxMode", Number(root, "bboxMode"), sprite?.BBoxMode);
        var sequence = root.TryGetProperty("sequence", out var s) ? s : default;
        Set("OriginX", Number(sequence, "xorigin"), sprite?.OriginX);
        Set("OriginY", Number(sequence, "yorigin"), sprite?.OriginY);
    }
}
