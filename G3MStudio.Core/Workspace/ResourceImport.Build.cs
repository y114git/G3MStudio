using System.Text.Json.Nodes;
using G3MStudio.Core.Localization;
using G3MLib.DataFile;
using G3MLib.DataFile.References;
using ImageMagick;

namespace G3MStudio.Core.Workspace;

public static partial class ResourceImport
{
    /// <summary>
    /// The one edit that imports the chosen items with the chosen parts; null when nothing would change. Pictures and audio that equal what the resource already holds are left
    /// alone. Sprites that get frames of another size change as <paramref name="sizeChange"/> says (<see cref="SpriteSizeChange.Default"/> when null) and are listed in
    /// <see cref="ImportBuild.Resized"/>. Throws (and changes nothing) when a file cannot be read. Hold the model read lock.
    /// </summary>
    public static ImportBuild Build(GameMakerData data, IEnumerable<(ImportItem Item, ImportAction Action)> choices, ImportParts parts, IReadOnlyList<string>? emitters = null, bool allowLarge = false, SpriteSizeChange? sizeChange = null)
    {
        var choiceList = choices.ToList();
        // A copy's name must not be one that an added resource of this import takes.
        var taken = choiceList.Where(c => c.Action == ImportAction.Add).Select(c => c.Item.Name).ToHashSet(StringComparer.Ordinal);
        var functions = new Dictionary<string, string>(StringComparer.Ordinal); // declared by the scripts of this import, with their entries
        var keys = new List<string>();
        var yyItems = new List<(ImportItem Item, string Name, bool Replace)>();
        var unchanged = 0;
        YyImportCommand? yy = null;
        var scratch = Directory.CreateTempSubdirectory("g3mstudio-import-").FullName;
        var addDir = Path.Combine(scratch, "add");
        var batch = new Batch([], [], Path.Combine(scratch, "replace"), Path.Combine(scratch, "current"), sizeChange ?? SpriteSizeChange.Default, []);
        var (commands, steps, replaceDir) = (batch.Commands, batch.Steps, batch.PackageDir);
        try
        {
            foreach (var (item, action) in choiceList)
            {
                var own = PartsTaken(item, action, parts);
                if (own == ImportParts.None) continue;
                var name = action == ImportAction.AddCopy ? CopyName(data, item.Name, taken) : item.Name;
                // The library reads .yy assets of these types in one go, as one edit built after the loop.
                if (item.Yy is not null && item.Type != "sprites")
                {
                    yyItems.Add((item, name, action == ImportAction.Replace));
                    keys.Add(ResourceTypes.KeyOf(item.Type, name));
                    continue;
                }

                var before = commands.Count + steps.Count;
                try
                {
                    switch (item.Type)
                    {
                        case "sprites":
                            Sprite(data, item, name, own, action == ImportAction.Replace, batch);
                            break;
                        case "sounds":
                            Sound(data, item, name, own, action == ImportAction.Replace, batch);
                            break;
                        case "scripts" when item.Code is not null:
                            var source = CodeFileImport.ReadText(item.Code);
                            var global = ScriptCalls.IsGlobalText(data, name, source);
                            var entry = (global ? "gml_GlobalScript_" : "gml_Script_") + name;
                            ScriptCalls.CheckFunctionsFree(data, entry, source);
                            if (global && ScriptCalls.DeclaredFunctions(data, source).FirstOrDefault(f => !functions.TryAdd(f, entry)) is { } twice) throw new InvalidOperationException(Localizer.Current.Format("codeText.functionTaken", ("name", twice), ("entry", functions[twice])));
                            commands.Add(new GroupCommand([new ResourceListCommand("scripts", ResourceListCommand.New, name, global: global), new EditCodeCommand(entry, source)]));
                            break;
                        case "code" when item.Code is not null:
                            var assembly = Path.GetExtension(item.Code).Equals(".asm", StringComparison.OrdinalIgnoreCase);
                            if (!assembly && SameCode(data, item.Name, CodeFileImport.ReadText(item.Code))) break;
                            commands.Add(CodeFileImport.BuildOne(new CodeFileMatch(item.Code, item.Name, assembly)));
                            break;
                        default:
                            if (action == ImportAction.AddCopy) throw new InvalidOperationException(Localizer.Current["importText.copyOnlySpritesSounds"]);
                            if (item is not { Folder: { } folder, LayoutFolder: { } layout }) throw new InvalidDataException(Localizer.Current["importText.notInExport"]);
                            CopyFolder(folder, Path.Combine(action == ImportAction.Replace ? replaceDir : addDir, layout, Path.GetFileName(folder)));
                            steps.Add(new CopyStep(item.Type, item.Name, action == ImportAction.Replace));
                            break;
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or MagickException or System.Text.Json.JsonException)
                {
                    throw new InvalidDataException($"{item.Name}: {e.Message}", e);
                }

                if (commands.Count + steps.Count > before) keys.Add(ResourceTypes.KeyOf(item.Type, name));
                else unchanged++;
            }

            if (yyItems.Count > 0)
            {
                yy = YyImportCommand.Build(yyItems, allowLarge);
                commands.Add(yy);
            }

            if (steps.Count > 0) commands.Add(Package(data, steps, replaceDir, addDir, emitters, allowLarge));
        }
        finally
        {
            CopyPackage.TryDelete(scratch);
        }

        return new ImportBuild(commands.Count switch { 0 => null, 1 => commands[0], _ => new GroupCommand(commands) }, keys, unchanged) { Yy = yy, Resized = batch.Resized };
    }

    // The settings and whole resources of the import as one package the library copies in.
    private static CopyResourcesCommand Package(GameMakerData data, List<CopyStep> steps, string replaceDir, string addDir, IReadOnlyList<string>? emitters, bool allowLarge)
    {
        try
        {
            // Only the emitters the chosen particle systems name come along, so a skipped system leaves its emitters as they are.
            var named = steps.Any(s => s.Type == "particleSystems") ? StringsIn(replaceDir, addDir, "ParticleSystems") : [];
            foreach (var emitter in emitters ?? [])
                if (named.Contains(Path.GetFileName(emitter))) CopyFolder(emitter, Path.Combine(replaceDir, "ParticleSystemEmitters", Path.GetFileName(emitter)));
            ClashingRoomsToAdd(data, steps, replaceDir, addDir);
            // New items come from another file's export or an older state: their room instance ids move above the ones in use, like in a copy.
            var lastId = Directory.Exists(addDir) ? CopyPackage.Prepare(addDir, new Dictionary<string, string>(), ResourceCopier.FirstFreeInstanceId(data)) : 0;
            // A replacing room keeps its ids; new instances placed later must start above them.
            lastId = Math.Max(lastId, (uint)Math.Min(uint.MaxValue, RoomIds(replaceDir).DefaultIfEmpty(0).Max()));
            if (Directory.Exists(addDir)) CopyFolder(addDir, replaceDir);
            return new CopyResourcesCommand(CopyPackage.Zip(replaceDir, allowLarge), CopyVersion.Of(data), steps, lastId);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            throw new InvalidDataException(e.Message, e);
        }
    }

    private static void Sprite(GameMakerData data, ImportItem item, string name, ImportParts own, bool replace, Batch batch)
    {
        var commands = batch.Commands;
        var frames = own.HasFlag(ImportParts.Pictures) ? item.Pictures.SelectMany(p => SheetSplit.Read(File.ReadAllBytes(p))).ToList() : null;
        if (frames is { Count: 0 }) frames = null;
        if (frames is not null && item.Strip > 1)
        {
            // the file may have changed since the scan: it must still be one picture whose width splits evenly, or pixels would be dropped
            if (frames is not [var strip] || strip.Width % item.Strip != 0) throw new InvalidDataException(Localizer.Current.Format("importText.stripChanged", ("name", item.Name), ("count", item.Strip)));
            frames = SheetSplit.Cut(strip, new FrameGrid(strip.Width / item.Strip, strip.Height, 0, 0, 0, 0), item.Strip);
        }
        // Trimmed frames go back to their place on the sprite's canvas, so every frame has the full size.
        if (frames is not null && item.Placement is { } placement) frames = placement.Apply(frames);
        var current = replace ? data.Sprites.FirstOrDefault(s => s?.Name?.Content == name) : null;
        if (!replace)
        {
            if (frames is null) throw new InvalidDataException(Localizer.Current["importText.newSpriteNeedsPictures"]);
            commands.Add(ResourceTemplates.NewSprite(data, name, frames));
        }

        var newFrames = replace && frames is not null && !SameFrames(data, name, frames);
        // New frames of another size move the box and the origin by the size choice, which wins over the box and origin the settings recorded.
        var resized = false;
        if (newFrames && current is not null && frames is [var first, ..] && (first.Width, first.Height) != ((int)current.Width, (int)current.Height))
        {
            resized = true;
            batch.Resized.Add(new SpriteResized(name, (int)current.Width, (int)current.Height, first.Width, first.Height));
        }

        if (newFrames && frames is not null) commands.Add(FramesImportCommand.Build(data, name, frames, true, change: batch.SizeChange));

        if (item.Yy is not null)
        {
            if (own.HasFlag(ImportParts.Properties) && !resized) YySpriteSettings(data, item, name, replace && !newFrames, commands);
            return;
        }

        if (!own.HasFlag(ImportParts.Properties) || item.Json is null) return;
        var json = JsonNode.Parse(File.ReadAllText(item.Json))?.AsObject() ?? throw new InvalidDataException(Localizer.Current.Format("importText.jsonEmpty", ("file", Path.GetFileName(item.Json))));
        // The settings never touch the frames, and the size settings and masks count only for frames of the recorded size and number.
        var recordedFrames = json["textureFrames"] is JsonArray list ? list.Count : -1;
        json.Remove("textureFrames");
        json.Remove("index");
        var (width, height, count) = frames is not null ? (frames[0].Width, frames[0].Height, frames.Count) : ((int)(current?.Width ?? 0), (int)(current?.Height ?? 0), current?.Textures.Count ?? 0);
        if (resized || json["width"]?.GetValue<long>() != width || json["height"]?.GetValue<long>() != height)
            foreach (var key in SizeKeys.Append("collisionMasks").Concat(resized ? ["originX", "originY"] : [])) json.Remove(key);
        // New pictures get the mask rebuilt from them; a recorded mask belongs to the old ones.
        else if (recordedFrames != count || newFrames) json.Remove("collisionMasks");
        json["name"] = name;
        if (replace && SameSettings(data, batch, "Sprites", name, json)) return;
        WriteJson(Path.Combine(batch.PackageDir, "Sprites", name), name + ".json", json);
        batch.Steps.Add(new CopyStep("sprites", name, true));
    }

    private static void Sound(GameMakerData data, ImportItem item, string name, ImportParts own, bool replace, Batch batch)
    {
        var commands = batch.Commands;
        var held = replace ? data.Sounds.ByName(name)?.AudioFile?.Data : null;
        var audio = own.HasFlag(ImportParts.Audio) && item.Audio is not null && !(held is not null && File.ReadAllBytes(item.Audio).AsSpan().SequenceEqual(held)) ? ReadAudio(item.Audio) : null;
        if (!replace)
        {
            if (audio is null) throw new InvalidDataException(Localizer.Current["importText.newSoundNeedsAudio"]);
            commands.Add(new GroupCommand([ResourceTemplates.New(data, "sounds", name), new ReplaceAudioCommand(name, audio, changeKind: true)]));
        }
        else if (audio is not null && !(held is not null && held.AsSpan().SequenceEqual(audio)))
            commands.Add(new ReplaceAudioCommand(name, audio, changeKind: true));

        if (!own.HasFlag(ImportParts.Properties) || item.Json is null) return;
        var json = JsonNode.Parse(File.ReadAllText(item.Json))?.AsObject() ?? throw new InvalidDataException(Localizer.Current.Format("importText.jsonEmpty", ("file", Path.GetFileName(item.Json))));
        foreach (var key in AudioKeys) json.Remove(key);
        json["name"] = name;
        if (replace && SameSettings(data, batch, "Sounds", name, json)) return;
        WriteJson(Path.Combine(batch.PackageDir, "Sounds", name), name + ".json", json);
        batch.Steps.Add(new CopyStep("sounds", name, true));
    }

    // A data file stores WAV or OGG: MP3 becomes OGG as GameMaker does when it compiles, and a 24 bit or float WAV is taken down to the 16 bit GameMaker plays.
    private static byte[] ReadAudio(string path)
    {
        var audio = File.ReadAllBytes(path);
        return SoundAudio.Format(audio) switch
        {
            "mp3" => AudioCodec.Convert(audio, "ogg"),
            "wav" => WavEdit.To16Bit(audio),
            "ogg" => audio,
            _ => throw new InvalidDataException(Localizer.Current.Format("importText.notAudioFormat", ("file", Path.GetFileName(path)))),
        };
    }

    private static bool SameFrames(GameMakerData data, string sprite, List<PixelBuffer> frames)
    {
        var target = data.Sprites.FirstOrDefault(s => s?.Name?.Content == sprite);
        if (target is null || target.Textures.Count != frames.Count || frames[0].Width != target.Width || frames[0].Height != target.Height) return false;
        for (var i = 0; i < frames.Count; i++)
        {
            if (target.Textures[i]?.Texture is not { } item) return false;
            var held = FramePicture.Read(data, sprite, i);
            if ((held.Width, held.Height) != (frames[i].Width, frames[i].Height))
            {
                // A trimmed frame is compared as it is drawn: its stored part at its offset on the full canvas.
                var full = new PixelBuffer(frames[i].Width, frames[i].Height);
                full.Place(held, item.TargetX, item.TargetY, blend: false);
                held = full;
            }

            if (held.Width != frames[i].Width || held.Height != frames[i].Height || !held.Data.AsSpan().SequenceEqual(frames[i].Data)) return false;
        }

        return true;
    }

    private static string CopyName(GameMakerData data, string name, HashSet<string> taken)
    {
        var copy = name + "_copy";
        for (var n = 2; RenameService.IsNameInUse(data, copy) || taken.Contains(copy); n++) copy = $"{name}_copy{n}";
        taken.Add(copy);
        return copy;
    }

    private static void WriteJson(string dir, string file, JsonObject json)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, file), json.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }

    // A replacing room from another file can hold instance ids that other rooms of this file use; such a room gets new ids like an added one. A room from this
    // file's own export keeps its ids, so code that names its instances still finds them.
    private static void ClashingRoomsToAdd(GameMakerData data, List<CopyStep> steps, string replaceDir, string addDir)
    {
        var rooms = Path.Combine(replaceDir, "Rooms");
        if (!Directory.Exists(rooms)) return;
        var replaced = steps.Where(s => s is { Type: "rooms", Replace: true }).Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        var inUse = data.Rooms.Where(r => r is not null && (r.Name?.Content is not { } n || !replaced.Contains(n))).SelectMany(r => RoomInstanceCommand.Lists(r).SelectMany(l => l)).Select(i => (long)i.InstanceID).ToHashSet();
        foreach (var room in Directory.GetDirectories(rooms).Order(StringComparer.Ordinal))
        {
            var ids = Directory.GetFiles(room, "*.json").SelectMany(f => InstanceIds(JsonNode.Parse(File.ReadAllText(f)))).ToList();
            if (!ids.Any(inUse.Contains))
            {
                // Rooms that keep their ids reserve them, so two incoming rooms with the same ids cannot both keep them.
                inUse.UnionWith(ids);
                continue;
            }

            Directory.CreateDirectory(Path.Combine(addDir, "Rooms"));
            Directory.Move(room, Path.Combine(addDir, "Rooms", Path.GetFileName(room)));
        }
    }

    private static IEnumerable<long> RoomIds(string dir) => Directory.Exists(Path.Combine(dir, "Rooms"))
        ? Directory.GetFiles(Path.Combine(dir, "Rooms"), "*.json", SearchOption.AllDirectories).SelectMany(f => InstanceIds(JsonNode.Parse(File.ReadAllText(f))))
        : [];

    // Every string value in the JSON files of one layout folder of the package (the names a resource refers to).
    private static HashSet<string> StringsIn(string replaceDir, string addDir, string layout) =>
        [.. new[] { replaceDir, addDir }.Select(d => Path.Combine(d, layout)).Where(Directory.Exists)
            .SelectMany(d => Directory.GetFiles(d, "*.json", SearchOption.AllDirectories)).SelectMany(f => Strings(JsonNode.Parse(File.ReadAllText(f))))];

    private static IEnumerable<string> Strings(JsonNode? node) => node switch
    {
        JsonObject obj => obj.SelectMany(p => Strings(p.Value)),
        JsonArray list => list.SelectMany(Strings),
        JsonValue v when v.TryGetValue<string>(out var text) => [text],
        _ => [],
    };

    // True when the GML equals what the entry decompiles to now, ignoring line endings and trailing blank lines.
    private static bool SameCode(GameMakerData data, string entry, string text)
    {
        static string Plain(string s) => s.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd();
        try
        {
            return Plain(CodeText.Decompile(data, entry)) == Plain(text);
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException or ArgumentException)
        {
            return false;
        }
    }

    private static IEnumerable<long> InstanceIds(JsonNode? node) => node switch
    {
        JsonObject obj => obj.SelectMany(p => p.Key == "instanceID" && p.Value is JsonValue v && v.TryGetValue<long>(out var id) ? [id] : InstanceIds(p.Value)),
        JsonArray list => list.SelectMany(InstanceIds),
        _ => [],
    };

    // True when every setting in the JSON already has that value: a JSON alone that matches the resource is no change and makes no undo step.
    private static bool SameSettings(GameMakerData data, Batch batch, string folder, string name, JsonObject json)
    {
        var file = Path.Combine(batch.CurrentDir, folder, name, name + ".json");
        if (!File.Exists(file)) ResourceTransfer.ExportFolder(new ExportSource(data, ""), batch.CurrentDir, folder, new HashSet<string>(StringComparer.Ordinal) { name }, null, CancellationToken.None);
        if (!File.Exists(file) || JsonNode.Parse(File.ReadAllText(file)) is not JsonObject current) return false;
        return json.All(p => JsonNode.DeepEquals(p.Value, current[p.Key]));
    }

    // What the build collects: edits that run first, then one package of settings and whole resources that the library imports. CurrentDir holds exports of the
    // resources as they are, to tell settings that change nothing.
    private sealed record Batch(List<EditCommand> Commands, List<CopyStep> Steps, string PackageDir, string CurrentDir, SpriteSizeChange SizeChange, List<SpriteResized> Resized);

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true);
        foreach (var dir in Directory.GetDirectories(from)) CopyFolder(dir, Path.Combine(to, Path.GetFileName(dir)));
    }
}
