using System.Globalization;
using G3MStudio.Core.Localization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using G3MLib.DataFile;
using G3MLib.DataFile.References;
using G3MLib.Modding.Internal;
using ImageMagick;

namespace G3MStudio.Core.Workspace;

/// <summary>The kinds of content an import can bring for a resource. Each is imported only when its files are there and the owner keeps it ticked.</summary>
[Flags]
public enum ImportParts
{
    None = 0,

    /// <summary>The .json file of a resource: settings of a sprite or sound, or the whole resource for the other types.</summary>
    Properties = 1,

    /// <summary>The frames of a sprite (.png and other pictures).</summary>
    Pictures = 2,

    /// <summary>The audio of a sound (.wav, .ogg, .mp3).</summary>
    Audio = 4,

    /// <summary>GML or assembly (.gml, .asm), and code entries of an exported folder.</summary>
    Code = 8,

    All = Properties | Pictures | Audio | Code,
}

/// <summary>What happens to one found resource.</summary>
public enum ImportAction
{
    /// <summary>The data file has no resource of this name; the import makes one.</summary>
    Add,

    /// <summary>The parts found replace those of the resource with the same name; the rest of it stays.</summary>
    Replace,

    /// <summary>A new resource under a free name, next to the one with the same name.</summary>
    AddCopy,

    Skip,

    /// <summary>Cannot be imported; <see cref="ImportItem.Refusal"/> says why.</summary>
    Refused,
}

/// <summary>
/// One resource found on disk and where its parts are. <see cref="Folder"/> is an item folder of the export layout that the library reads whole
/// (every type except sprites and sounds, whose pictures and audio Studio reads itself).
/// </summary>
public sealed record ImportItem(string Type, string Name, ImportParts Parts, bool Exists)
{
    public string? Json { get; init; }

    public IReadOnlyList<string> Pictures { get; init; } = [];

    /// <summary>The number of frames side by side in the one picture of a sprite named with _stripN (hero_strip8.png); 0 when the picture is not a strip.</summary>
    public int Strip { get; init; }

    /// <summary>Frame count and size read from the picture headers, or null when the pictures were not read.</summary>
    public (int Count, int Width, int Height)? Frames { get; init; }

    /// <summary>The size of each picture frame, in order (a GIF counts each of its frames).</summary>
    public IReadOnlyList<(int Width, int Height)> Sizes { get; init; } = [];

    /// <summary>Where trimmed frames go on the sprite's canvas, or null when the pictures are the frames as they are.</summary>
    public FramePlacement? Placement { get; init; }

    public string? Audio { get; init; }

    /// <summary>The sound of this name keeps its audio outside the data file: its audio cannot be replaced, but a copy can take it.</summary>
    public bool AudioOutside { get; init; }

    /// <summary>A loose .gml or .asm file, and the code entry it fills.</summary>
    public string? Code { get; init; }

    public string? Folder { get; init; }

    /// <summary>The folder of the export layout the item belongs in (Sprites, GameObjects).</summary>
    public string? LayoutFolder { get; init; }

    /// <summary>The GameMaker IDE asset (.yy) this item comes from; the library reads it, so the other fields only describe it for the preview.</summary>
    public string? Yy { get; init; }

    public string? Refusal { get; init; }

    /// <summary>A part that is left out, and why; the rest of the item is imported.</summary>
    public string? Note { get; init; }

    public string Key => ResourceTypes.KeyOf(Type, Name);

    /// <summary>Sprites and sounds can be added under a second name; the other types are read by the library under their own name only.</summary>
    public bool CanCopy => Type is "sprites" || (Type is "sounds" && Yy is null);
}

/// <summary>Everything a scan found: the resources, and the files and folders it could not use with the reason.</summary>
public sealed record ImportScan(IReadOnlyList<ImportItem> Items, IReadOnlyList<string> Ignored, IReadOnlyList<string> Emitters)
{
    /// <summary>Every kind of part that some importable item carries; the preview offers a checkbox only for these.</summary>
    public ImportParts Parts => Items.Where(i => i.Refusal is null).Aggregate(ImportParts.None, (all, i) => all | i.Parts);
}

/// <summary>The import's edit, the keys of the resources it changes (copies under their new names), and how many it left alone because their files hold what they already have.</summary>
public sealed record ImportBuild(EditCommand? Command, IReadOnlyList<string> Keys, int Unchanged)
{
    /// <summary>The part of the edit that reads .yy assets; after it ran, its <see cref="YyImportCommand.Skipped"/> lists what the library left out.</summary>
    public YyImportCommand? Yy { get; init; }

    /// <summary>The sprites whose new frames have another size than the sprite, so the caller can ask how they change (<see cref="SpriteSizeChange"/>).</summary>
    public IReadOnlyList<SpriteResized> Resized { get; init; } = [];

    public int Changed => Keys.Count;
}

/// <summary>A sprite of <see cref="OldWidth"/> by <see cref="OldHeight"/> pixels that an import gives frames of another size.</summary>
public sealed record SpriteResized(string Sprite, int OldWidth, int OldHeight, int Width, int Height);

/// <summary>
/// Import from disk as one undoable edit. A scan reads what a folder or a set of files holds: an exported folder (Sprites/name/name.json and name_0.png), one type
/// folder, one item folder, or loose files (pictures named name_0.png, name_1.png become the frames of sprite name, as UndertaleModTool exports them; sounds,
/// GML). Each part means only itself: a .json changes settings and keeps the frames or audio, pictures change frames and keep the settings, both change both.
/// </summary>
public static partial class ResourceImport
{
    private static readonly string[] AudioKinds = [".wav", ".ogg", ".mp3"];
    private static readonly string[] CodeKinds = [".gml", ".asm"];

    // Export layout folders by the Explorer type they hold. Emitters come with their particle systems.
    private static readonly Dictionary<string, string> TypeOfFolder = ResourceTransfer.Folders
        .Where(p => CopyPlanner.Supported.Contains(p.Key)).SelectMany(p => p.Value.Select(f => (Folder: f, Type: p.Key)))
        .Where(p => p.Folder != "ParticleSystemEmitters").ToDictionary(p => p.Folder, p => p.Type, StringComparer.Ordinal);

    // Sound settings that describe the stored audio rather than how it plays: they follow the audio, never a .json alone.
    private static readonly string[] AudioKeys = ["audioID", "groupID", "audioGroupName", "type", "flags", "audioLength", "file"];

    // Sprite settings that only hold for frames of the recorded size and count.
    private static readonly string[] SizeKeys = ["width", "height", "marginLeft", "marginRight", "marginTop", "marginBottom"];

    /// <summary>What the paths hold. Hold the model read lock when called off the UI thread.</summary>
    public static ImportScan Scan(GameMakerData data, IEnumerable<string> paths)
    {
        var items = new List<ImportItem>();
        var ignored = new List<string>();
        var emitters = new List<string>();
        var loose = new List<string>();
        var yyFiles = new List<string>();
        foreach (var raw in paths)
        {
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
            if (File.Exists(path))
            {
                // The .json of an exported room, object or other whole resource is that resource: its folder is read as when the folder is picked.
                // A sprite's or sound's .json stays loose, where it means its settings only.
                var home = Path.GetDirectoryName(path) ?? "";
                var layoutName = Path.GetFileName(Path.GetDirectoryName(home) ?? "");
                if (Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase) && TypeOfFolder.TryGetValue(layoutName, out var type)
                    && type is not ("sprites" or "sounds"))
                {
                    items.Add(ScanItemFolder(data, layoutName, home));
                    continue;
                }

                (Path.GetExtension(path).Equals(".yy", StringComparison.OrdinalIgnoreCase) ? yyFiles : loose).Add(path);
                continue;
            }

            if (!Directory.Exists(path))
            {
                ignored.Add(Localizer.Current.Format("importText.notFound", ("path", raw)));
                continue;
            }

            if (ScanYyFolder(data, path, items, ignored)) continue;
            var name = Path.GetFileName(path);
            var parent = Path.GetFileName(Path.GetDirectoryName(path) ?? "");
            if (IsLayoutFolder(name)) ScanTypeFolder(data, path, items, ignored, emitters, loose);
            else if (TypeOfFolder.ContainsKey(parent)) items.Add(ScanItemFolder(data, parent, path));
            else
            {
                var layout = Directory.GetDirectories(path).Where(d => IsLayoutFolder(Path.GetFileName(d))).ToList();
                foreach (var folder in layout) ScanTypeFolder(data, folder, items, ignored, emitters, loose);
                loose.AddRange(Directory.GetFiles(path));
                // A folder of loose files may keep each sprite's frames in a folder of its own.
                if (layout.Count == 0) loose.AddRange(Directory.GetDirectories(path).SelectMany(Directory.GetFiles));
            }
        }

        items.AddRange(ScanLoose(data, loose, ignored));
        ScanYy(data, yyFiles, items, ignored);
        return new ImportScan(Twice(items), ignored, emitters);
    }

    /// <summary>True for a file the import reads (a picture, sound, GML, ASM or JSON file) and for a folder of the export layout; drop uses it to tell an import from a file to open.</summary>
    public static bool CanImport(string path)
    {
        if (File.Exists(path)) return FileImport.TypeOf(path) is not null || Path.GetExtension(path).ToLowerInvariant() is ".asm" or ".json" or ".yy";
        if (!Directory.Exists(path)) return false;
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (YyFilesIn(full).Any()) return true;
        if (IsLayoutFolder(Path.GetFileName(full)) || TypeOfFolder.ContainsKey(Path.GetFileName(Path.GetDirectoryName(full) ?? ""))) return true;
        try
        {
            return Directory.GetDirectories(full).Any(d => IsLayoutFolder(Path.GetFileName(d)))
                || Directory.EnumerateFiles(full, "*", new EnumerationOptions { MaxRecursionDepth = 1, RecurseSubdirectories = true }).Any(CanImport);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsLayoutFolder(string name) => TypeOfFolder.ContainsKey(name) || ResourceTypeRegistry.ImportOrder.Contains(name);

    // Files right inside a type folder are loose files someone put there, not part of the layout.
    private static void ScanTypeFolder(GameMakerData data, string folder, List<ImportItem> items, List<string> ignored, List<string> emitters, List<string> loose)
    {
        var name = Path.GetFileName(folder);
        loose.AddRange(Directory.GetFiles(folder));
        if (name == "ParticleSystemEmitters") emitters.AddRange(Directory.GetDirectories(folder));
        else if (!TypeOfFolder.ContainsKey(name)) ignored.Add(Localizer.Current.Format("importText.folderNotImported", ("name", name)));
        else items.AddRange(Directory.GetDirectories(folder).Select(d => ScanItemFolder(data, name, d)));
    }

    // An item folder of the export layout: Type/name or Type/name__idx0001, with name.json and the files of its parts.
    private static ImportItem ScanItemFolder(GameMakerData data, string layoutFolder, string dir)
    {
        var type = TypeOfFolder[layoutFolder];
        var leaf = Path.GetFileName(dir);
        var index = leaf.IndexOf("__idx", StringComparison.Ordinal);
        var stem = index > 0 ? leaf[..index] : leaf;
        // Most types write name.json; objects and rooms write object.json and room.json.
        var json = Path.Combine(dir, stem + ".json");
        if (!File.Exists(json) && Directory.GetFiles(dir, "*.json") is [var only]) json = only;
        var item = new ImportItem(type, stem, ImportParts.None, false) { LayoutFolder = layoutFolder };
        if (File.Exists(json))
        {
            item = item with { Json = json, Parts = ImportParts.Properties };
            try
            {
                if (JsonNode.Parse(File.ReadAllText(json))?["name"]?.GetValue<string>() is { Length: > 0 } recorded) item = item with { Name = recorded };
            }
            catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or FormatException)
            {
                item = item with { Refusal = Localizer.Current.Format("importText.notValidJson", ("file", Path.GetFileName(json))) };
            }
        }

        if (!CopyPackage.IsSafeName(item.Name)) item = item with { Refusal = Localizer.Current.Format("importText.badFileName", ("name", item.Name)) };
        item = item with { Exists = CopyPlanner.Exists(data, type, item.Name) };
        switch (type)
        {
            case "sprites":
                var pngs = Directory.GetFiles(dir).Where(f => Path.GetExtension(f).Equals(".png", StringComparison.OrdinalIgnoreCase)).ToList();
                var frames = pngs.Select(f => (File: f, Frame: FrameOf(Path.GetFileNameWithoutExtension(f), stem))).ToList();
                // A renamed or copied folder keeps the old picture names: the frames go by the number at the end of each name.
                if (frames.Count > 1 && frames.All(f => f.Frame < 0)) frames = ByTrailingNumber(pngs);
                if (frames.Count > 0) item = WithPictures(item with { Parts = item.Parts | ImportParts.Pictures }, frames);
                break;
            case "sounds":
                if (AudioKinds.Select(k => Path.Combine(dir, stem + k)).FirstOrDefault(File.Exists) is { } audio) item = item with { Audio = audio, Parts = item.Parts | ImportParts.Audio };
                break;
            case "code":
                // An entry the data file has gets its GML as a code edit; a new one comes in with the resource that owns it.
                var gml = Path.Combine(dir, stem + ".gml");
                item = item with { Folder = dir, Code = item.Exists && File.Exists(gml) ? gml : null, Parts = File.Exists(gml) ? ImportParts.Code : ImportParts.None };
                break;
            default:
                item = item with { Folder = dir };
                break;
        }

        return Settle(data, item);
    }

    // Loose files: pictures by sprite (name.png, or name_0.png, name_1.png as frames), sounds, GML, and .json files that go with a sprite or sound of the same name.
    private static List<ImportItem> ScanLoose(GameMakerData data, List<string> files, List<string> ignored)
    {
        var sprites = (data.Sprites ?? []).Select(s => s?.Name?.Content).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var pictures = new Dictionary<string, List<(string File, int Frame)>>(StringComparer.Ordinal);
        var strips = new Dictionary<string, int>(StringComparer.Ordinal);
        var sounds = new Dictionary<string, string>(StringComparer.Ordinal);
        var jsons = new List<string>();
        var items = new List<ImportItem>();
        foreach (var file in files.Distinct(StringComparer.Ordinal))
        {
            var kind = Path.GetExtension(file).ToLowerInvariant();
            var stem = Path.GetFileNameWithoutExtension(file);
            if (FileImport.Pictures.Contains(kind))
            {
                var name = FileImport.Clean(stem);
                var frame = -1;
                if (!sprites.Contains(name) && SheetSplit.StripCount(file) is > 1 and var strip)
                {
                    // hero_strip8.png is sprite hero with 8 frames side by side, as GameMaker exports a strip
                    name = FileImport.Clean(stem[..stem.LastIndexOf("_strip", StringComparison.OrdinalIgnoreCase)]);
                    strips[name] = strip;
                }
                else if (!sprites.Contains(name) && FrameName().Match(stem) is { Success: true } m && int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                    (name, frame) = (FileImport.Clean(m.Groups[1].Value), number);
                if (!pictures.TryGetValue(name, out var list)) pictures[name] = list = [];
                list.Add((file, frame));
            }
            else if (AudioKinds.Contains(kind))
            {
                var name = FileImport.Clean(stem);
                if (!sounds.TryAdd(name, file)) items.Add(new ImportItem("sounds", name, ImportParts.Audio, false) { Refusal = Localizer.Current.Format("importText.duplicateAudio", ("name", name)) });
            }
            else if (CodeKinds.Contains(kind)) items.Add(LooseCode(data, file));
            else if (kind == ".json") jsons.Add(file);
            else ignored.Add(Localizer.Current.Format("importText.unsupportedFile", ("file", Path.GetFileName(file))));
        }

        // Numbered pictures are frames only when the numbers start at 0 (name_0, name_1); a lone hp_2.png is the sprite hp_2.
        foreach (var (group, list) in pictures.Where(p => p.Value.All(f => f.Frame > 0)).ToList())
        {
            pictures.Remove(group);
            if (list.Count > 1) ignored.Add(Localizer.Current.Format("importText.framesFromOne", ("group", group), ("first", list.Min(f => f.Frame))));
            foreach (var (file, _) in list)
            {
                var whole = FileImport.Clean(Path.GetFileNameWithoutExtension(file));
                if (!pictures.TryGetValue(whole, out var own)) pictures[whole] = own = [];
                own.Add((file, -1));
            }
        }

        var named = pictures.Select(p => WithPictures(new ImportItem("sprites", p.Key, ImportParts.Pictures, CopyPlanner.Exists(data, "sprites", p.Key)) { Strip = strips.GetValueOrDefault(p.Key) }, p.Value)).ToList();
        named.AddRange(sounds.Select(s => new ImportItem("sounds", s.Key, ImportParts.Audio, CopyPlanner.Exists(data, "sounds", s.Key)) { Audio = s.Value }));
        foreach (var json in jsons)
        {
            var name = FileImport.Clean(Path.GetFileNameWithoutExtension(json));
            var at = named.FindIndex(i => i.Name == name);
            if (at >= 0 && named[at].Json is { } first) ignored.Add(Localizer.Current.Format("importText.jsonAlreadySettings", ("file", Path.GetFileName(json)), ("first", Path.GetFileName(first)), ("name", name)));
            else if (at >= 0) named[at] = named[at] with { Json = json, Parts = named[at].Parts | ImportParts.Properties, Refusal = named[at].Refusal ?? JsonRefusal(json) };
            else if (CopyPlanner.Exists(data, "sprites", name) || CopyPlanner.Exists(data, "sounds", name))
                named.Add(new ImportItem(CopyPlanner.Exists(data, "sprites", name) ? "sprites" : "sounds", name, ImportParts.Properties, true) { Json = json, Refusal = JsonRefusal(json) });
            else ignored.Add(Localizer.Current.Format("importText.jsonNoOwner", ("file", Path.GetFileName(json))));
        }

        items.AddRange(named.Select(i => Settle(data, i)));
        return items;
    }

    // A loose .json is read when the import is built; a broken one is refused here, so it does not stop the rest of the import.
    private static string? JsonRefusal(string json)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(json)) is JsonObject ? null : Localizer.Current.Format("importText.notJsonObject", ("file", Path.GetFileName(json)));
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            return Localizer.Current.Format("importText.notValidJson", ("file", Path.GetFileName(json)));
        }
    }

    // A .gml or .asm file fills the code entry it is named after, or the script of that name; another .gml file becomes a new script.
    private static ImportItem LooseCode(GameMakerData data, string file)
    {
        var stem = Path.GetFileNameWithoutExtension(file);
        var assembly = Path.GetExtension(file).Equals(".asm", StringComparison.OrdinalIgnoreCase);
        // GameMaker 2.3 and later keep a script's code in gml_GlobalScript_<name>.
        var entry = new[] { stem, "gml_Script_" + stem, "gml_GlobalScript_" + stem }.FirstOrDefault(e => data.Code.ByName(e) is { ParentEntry: null });
        if (entry is not null) return new ImportItem("code", entry, ImportParts.Code, true) { Code = file };
        if (assembly) return new ImportItem("code", stem, ImportParts.Code, false) { Code = file, Refusal = Localizer.Current["importText.asmNeedsEntry"] };
        // gml_Object_obj_x_Step_0.gml names a code entry, as UndertaleModTool exports it; it is not meant as a new script
        if (stem.StartsWith("gml_", StringComparison.Ordinal)) return new ImportItem("code", stem, ImportParts.Code, false) { Code = file, Refusal = Localizer.Current.Format("importText.noCodeEntry", ("name", stem)) };
        var name = FileImport.Clean(stem);
        var taken = RenameService.IsNameInUse(data, name);
        return new ImportItem("scripts", name, ImportParts.Code, false) { Code = file, Refusal = taken ? Localizer.Current.Format("importText.nameTaken", ("name", name)) : null };
    }

    // Frames in order of their number with the size of each; refuses two files for one frame. Mixed sizes are placed or refused in Settle, which knows the .json and the data file.
    private static ImportItem WithPictures(ImportItem item, List<(string File, int Frame)> frames)
    {
        var ordered = frames.OrderBy(f => f.Frame).ThenBy(f => f.File, StringComparer.Ordinal).ToList();
        item = item with { Pictures = [.. ordered.Select(f => f.File)] };
        if (ordered.GroupBy(f => f.Frame).FirstOrDefault(g => g.Skip(1).Any()) is { } twice)
            return item with { Refusal = twice.Key < 0 ? Localizer.Current.Format("importText.duplicatePicture", ("name", item.Name)) : Localizer.Current.Format("importText.duplicateFrame", ("frame", twice.Key), ("name", item.Name)) };
        if (ordered.Count > 1 && ordered[0].Frame < 0) return item with { Refusal = Localizer.Current.Format("importText.noFrameNumber", ("file", Path.GetFileName(ordered[0].File)), ("name", item.Name)) };
        try
        {
            var sizes = new List<(int Width, int Height)>();
            foreach (var (file, _) in ordered)
            {
                if (Path.GetExtension(file).Equals(".gif", StringComparison.OrdinalIgnoreCase)) sizes.AddRange(SheetSplit.Read(File.ReadAllBytes(file)).Select(f => (f.Width, f.Height)));
                else
                {
                    var info = new MagickImageInfo(file);
                    sizes.Add(((int)info.Width, (int)info.Height));
                }
            }

            if (item.Strip > 1)
            {
                if (item.Strip > SheetSplit.MaxFrames) return item with { Refusal = Localizer.Current.Format("importText.stripTooMany", ("max", SheetSplit.MaxFrames)) };
                if (sizes.Count != 1) return item with { Refusal = Localizer.Current.Format("importText.stripOnePicture", ("name", item.Name)) };
                if (sizes[0].Width % item.Strip != 0)
                    return item with { Refusal = Localizer.Current.Format("importText.stripNotSplit", ("file", Path.GetFileName(ordered[0].File)), ("count", item.Strip), ("width", sizes[0].Width)) };
                sizes = [.. Enumerable.Repeat((sizes[0].Width / item.Strip, sizes[0].Height), item.Strip)];
            }

            item = item with { Frames = (sizes.Count, sizes[0].Width, sizes[0].Height), Sizes = sizes };
            if (ordered.Count > 1 && ordered.Any(f => Path.GetExtension(f.File).Equals(".gif", StringComparison.OrdinalIgnoreCase)))
                return item with { Refusal = Localizer.Current.Format("importText.gifWithOthers", ("name", item.Name)) };
        }
        catch (Exception e) when (e is MagickException or IOException or UnauthorizedAccessException)
        {
            return item with { Refusal = Localizer.Current.Format("importText.pictureUnreadable", ("name", item.Name), ("reason", e.Message)) };
        }

        return item;
    }

    // The checks that need the data file: a name another resource uses, a new resource without the part it cannot be made without, audio kept elsewhere.
    private static ImportItem Settle(GameMakerData data, ImportItem item)
    {
        if (item.Refusal is not null) return item;
        if (item is { Type: "sprites", Sizes.Count: > 0 })
        {
            // A GameMaker IDE sprite stores every frame at the sprite's full size; only an export of a data file has trimmed frames.
            var (placement, refusal) = FramePlacement.For(data, item.Name, item.Yy is null ? item.Json : null, item.Sizes, readBack: item.Yy is null);
            if (refusal is not null) return item with { Refusal = refusal };
            if (placement is not null) item = item with { Placement = placement, Frames = (item.Sizes.Count, placement.Width, placement.Height) };
        }

        if (item.Parts == ImportParts.None) return item with { Refusal = Localizer.Current["importText.nothingReadable"] };
        if (item is { Type: "code", Exists: true } && data.Code.ByName(item.Name) is { ParentEntry: { } parent })
            return item with { Refusal = Localizer.Current.Format("importText.sharedCode", ("parent", parent.Name?.Content ?? "")) };
        if (!item.Exists && item.Type != "code" && RenameService.IsNameInUse(data, item.Name) && !item.CanCopy)
            return item with { Refusal = Localizer.Current.Format("importText.nameTaken", ("name", item.Name)) };
        if (item.Yy is not null && item.Type != "sprites") return item;
        if (!item.Exists && item.Type == "sprites" && !item.Parts.HasFlag(ImportParts.Pictures)) return item with { Refusal = Localizer.Current["importText.newSpriteNeedsPictures"] };
        if (!item.Exists && item.Type == "sounds" && !item.Parts.HasFlag(ImportParts.Audio)) return item with { Refusal = Localizer.Current["importText.newSoundNeedsAudio"] };
        if (item.Exists && item.Type == "sounds" && item.Parts.HasFlag(ImportParts.Audio) && data.Sounds.ByName(item.Name)?.AudioFile is null)
        {
            return item with { AudioOutside = true, Note = Localizer.Current["importText.audioOutside"] };
        }

        return item;
    }

    // The same resource found twice (two folders, or a folder and a file): the first one counts.
    private static List<ImportItem> Twice(List<ImportItem> items)
    {
        // Resource names are shared by every type, so two new resources of different types cannot both take one name.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return [.. items.Select(i => i.Refusal is null && !seen.Add(i.Exists || i.Type == "code" ? i.Key : "new:" + i.Name) ? i with { Refusal = Localizer.Current.Format("importText.foundTwice", ("name", i.Name)) } : i)];
    }

    private static int FrameOf(string fileStem, string name) =>
        fileStem.StartsWith(name + "_", StringComparison.Ordinal) && int.TryParse(fileStem[(name.Length + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1;

    /// <summary>
    /// The pictures picked for an existing sprite, as its new frames: in the order of the number at the end of each name (walk2 before walk10), the rest by name.
    /// Building it with <see cref="ImportAction.Replace"/> replaces every frame.
    /// </summary>
    public static ImportItem FramesFor(GameMakerData data, string sprite, IReadOnlyList<string> files)
    {
        // A picture named like the sprite it replaces (bg_strip4.png for sprite bg_strip4) is one frame, as in the folder import
        var item = Settle(data, WithPictures(new ImportItem("sprites", sprite, ImportParts.Pictures, CopyPlanner.Exists(data, "sprites", sprite)) { Strip = files is [var one] && FileImport.Clean(Path.GetFileNameWithoutExtension(one)) != sprite ? SheetSplit.StripCount(one) ?? 0 : 0 }, ByTrailingNumber(files)));
        // Trimmed frames can be matched to new pictures one by one only; with another count nothing says where the pictures go and the sprite would come out broken.
        if (item.Refusal is null && item.Placement is null && data.Sprites.FirstOrDefault(s => s?.Name?.Content == sprite) is { } held && held.Textures.Count != item.Sizes.Count
            && FramePicture.HasTrimmedFrames(held) && item.Sizes.Any(size => size != ((int)held.Width, (int)held.Height)))
            return item with { Refusal = Localizer.Current.Format("importText.framesCountTrimmed", ("name", sprite), ("held", held.Textures.Count), ("count", item.Sizes.Count)) };
        return item;
    }

    // Pictures in the order of the number at the end of each name (walk2 before walk10), the rest by name, numbered from 0.
    private static List<(string File, int Frame)> ByTrailingNumber(IEnumerable<string> files) =>
        [.. files.OrderBy(f => TrailingNumber().Match(Path.GetFileNameWithoutExtension(f)) is { Success: true } m && long.TryParse(m.Value, CultureInfo.InvariantCulture, out var n) ? n : long.MaxValue)
            .ThenBy(f => f, StringComparer.OrdinalIgnoreCase).Select((f, i) => (f, i))];

    /// <summary>
    /// The parts of an item the import takes with the ticked kinds, or None when it is left out: a new sprite without its pictures and a new sound without its audio
    /// cannot be made. A new code entry always comes with the resource that owns it, ticked or not.
    /// </summary>
    public static ImportParts PartsTaken(ImportItem item, ImportAction action, ImportParts parts)
    {
        if (action is ImportAction.Skip or ImportAction.Refused) return ImportParts.None;
        var own = item is { Type: "code", Exists: false } ? item.Parts : item.Parts & parts;
        if (action == ImportAction.Replace && item.AudioOutside) own &= ~ImportParts.Audio;
        var adding = action is ImportAction.Add or ImportAction.AddCopy;
        return adding && ((item.Type == "sprites" && !own.HasFlag(ImportParts.Pictures)) || (item.Type == "sounds" && !own.HasFlag(ImportParts.Audio))) ? ImportParts.None : own;
    }

    /// <summary>What happens to an item when the owner changes nothing: replace what exists, add what is new, a second name for a sprite or sound whose name another resource uses.</summary>
    public static ImportAction DefaultAction(GameMakerData data, ImportItem item) =>
        item.Refusal is not null ? ImportAction.Refused
        : item.Exists ? ImportAction.Replace
        : item.Type != "code" && RenameService.IsNameInUse(data, item.Name) ? ImportAction.AddCopy
        : ImportAction.Add;

    [GeneratedRegex(@"^(.+)_(\d+)$")]
    private static partial Regex FrameName();

    [GeneratedRegex(@"\d+$")]
    private static partial Regex TrailingNumber();
}
