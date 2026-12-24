using G3MLib.DataFile.References;
using G3MLib.DataFile;
using G3MLib.DataFile.Models;

namespace G3MStudio.Core.Workspace;

/// <summary>A new resource name is not a plain GML name, or another resource has it; the owner may use it anyway (it is still a safe file name).</summary>
public sealed class UnusualNameException(string message, bool taken = false) : InvalidOperationException(message)
{
    public bool Taken { get; } = taken;
}

/// <summary>
/// Creates an empty resource (object, script, path or timeline) or deletes one. Undo puts the lists back as they were. A delete leaves the code of
/// the resource out too (the events of an object, the code of a script); the caller checks first that nothing uses it.
/// </summary>
public sealed class ResourceListCommand : EditCommand
{
    public const string Name = "resourceList";
    public const string New = "new";
    public const string Delete = "delete";

    /// <summary>Types that can be created from nothing.</summary>
    /// <summary>False when the data file has no section for the type (an older game has no particle systems), so a new one cannot be added.</summary>
    public static bool CanHold(GameMakerData data, string type) => ResourceTypes.All.FirstOrDefault(t => t.Key == type)?.Items(data) is not null;

    public static readonly string[] Creatable = ["objects", "scripts", "paths", "timelines", "sounds", "rooms", "sprites", "shaders", "fonts", "sequences", "animationCurves", "particleSystems", "extensions"];

    /// <summary>Types that can be deleted.</summary>
    public static readonly string[] Deletable = ["objects", "sprites", "sounds", "paths", "scripts", "shaders", "fonts", "timelines", "rooms", "animationCurves", "sequences", "particleSystems", "tileSets", "extensions"];

    /// <summary>Entries of the function and variable tables: deleted one by one from their own flow (see <see cref="FunctionDeletion"/>), never by the bulk delete.</summary>
    public static bool IsTableEntry(string type) => type is "functions" or "variables";

    private readonly string _type, _operation, _name;
    private List<GameMakerCode>? _code;
    private List<GameMakerCodeLocals>? _locals;
    private List<GameMakerEmbeddedAudio>? _audio;
    private bool _audioRemoved;
    private List<GameMakerScript>? _scripts;
    private List<GameMakerFunction>? _functions;
    private GameMakerSprite? _newSprite;
    private GameMakerTexturePageItem? _newFontSheet;
    private object? _item;
    private List<GameMakerGameObject.Event>? _shifted;
    private int _at = -1;

    private readonly bool _global;
    private bool _force;
    private List<(IList<GameMakerGameObject.Event> Live, List<GameMakerGameObject.Event> Before)>? _collisionLists;
    private List<(IList<GameMakerGlobalInit> Live, List<GameMakerGlobalInit> Before)>? _inits;

    // force: the owner chose to go on where Studio would refuse: a new name that is unusual or taken (still a safe file name), or a delete that removes the collision events aimed at the object, or a script whose functions other code calls.
    // global: a new script is a global script (code gml_GlobalScript_name, started with the game, its functions callable by plain name) instead of a function body (gml_Script_name).
    public ResourceListCommand(string type, string operation, string name, bool force = false, bool global = false) => (_type, _operation, _name, _force, _global) = (type, operation, name, force, global);

    /// <summary>The scripts the same group deletes: a call from one of them does not hold a script back.</summary>
    internal IReadOnlySet<string>? LeavingScripts { get; init; }

    public override string Kind => Name;

    public override string Editor => _type;

    public override IReadOnlyDictionary<string, string> Args
    {
        get
        {
            var args = new Dictionary<string, string> { ["type"] = _type, ["operation"] = _operation, ["name"] = _name };
            if (_force) args["force"] = "1";
            if (_global) args["global"] = "1";
            return args;
        }
    }

    public override IReadOnlyList<ProjectTouch>? Touches => _touches;

    private IReadOnlyList<ProjectTouch>? _touches;

    public static ResourceListCommand FromArgs(IReadOnlyDictionary<string, string> a) => new(a["type"], a["operation"], a["name"], a.ContainsKey("force"), a.ContainsKey("global"));

    public override void Apply(GameMakerData data)
    {
        var (codeBefore, localsBefore, audioBefore) = (new List<GameMakerCode>(data.Code ?? []), data.CodeLocals is { } l ? new List<GameMakerCodeLocals>(l) : null, new List<GameMakerEmbeddedAudio>(data.EmbeddedAudio ?? []));
        var texturesBefore = data.EmbeddedTextures?.Count ?? 0;
        if (_operation == New) Create(data);
        else if (_operation == Delete) Remove(data);
        else throw new InvalidDataException($"Unknown resource operation '{_operation}'.");
        (_code, _locals, _audio) = (codeBefore, localsBefore, audioBefore);
        _touches = ProjectTouches(data, codeBefore, texturesBefore);
    }

    // The project files are keyed by project type ("Sounds", not the list key "sounds") and name. Lists numbered by position (embedded audio
    // and textures), the start and end script lists and the collision events of other objects have no name to write by: then all of it is written.
    private List<ProjectTouch>? ProjectTouches(GameMakerData data, List<GameMakerCode> codeBefore, int texturesBefore)
    {
        if (_item is null || RenameResourceCommand.ProjectTypes(_item) is not { } types || _audio?.Count != (data.EmbeddedAudio?.Count ?? 0) || texturesBefore != (data.EmbeddedTextures?.Count ?? 0)
            || _scripts?.Count - data.Scripts.Count > 1 || _shifted is { Count: > 0 } || _collisionLists is { Count: > 0 } || (_inits ?? []).Any(p => p.Live.Count != p.Before.Count))
            return null;
        var code = codeBefore.Except(data.Code ?? []).Concat((data.Code ?? []).Except(codeBefore)).Select(c => c?.Name?.Content).OfType<string>();
        return [.. types.Select(t => new ProjectTouch(t, RenameResourceCommand.WholeFile.Contains(t) ? null : _name)), .. code.Select(n => new ProjectTouch("CodeEntries", n)),
            new("CodeEntries", null), new("Strings", null), new("Functions", null), new("Variables", null)]; // the unnamed code touch tells the editor caches to start over
    }

    /// <summary>
    /// The one name rule of new and duplicated resources: a name that cannot be a file name is always refused; a name that is not a plain GML name (or is a keyword)
    /// throws <see cref="UnusualNameException"/> unless <paramref name="force"/> (the risky-actions setting or the owner's second try).
    /// </summary>
    public static void CheckPlainName(string name, bool force)
    {
        var unusual = !RenameService.IsValidName(name);
        if (unusual && !CopyPackage.IsSafeName(name)) throw new InvalidOperationException($"'{name}' cannot be a name: it is empty, too long, or has characters that a file name cannot hold (slash, colon and others), and resources are stored as files.");
        if (unusual && !force) throw new UnusualNameException($"'{name}' is not a plain name: letters, digits and underscores, not starting with a digit. Code cannot use other names. Allow risky actions in Settings > Advanced to use it anyway.");
    }

    private void CheckName(GameMakerData data)
    {
        CheckPlainName(_name, _force);
        var taken = RenameService.IsNameInUse(data, _name) || _type == "scripts" && (data.Code?.ByName("gml_Script_" + _name) is not null || data.Code?.ByName("gml_GlobalScript_" + _name) is not null);
        if (taken && !_force) throw new UnusualNameException($"A resource or code entry named '{_name}' exists already. Allow risky actions in Settings > Advanced to use the name twice anyway.", true);
    }

    private void Create(GameMakerData data)
    {
        if (!Creatable.Contains(_type)) throw new InvalidOperationException($"A new {_type} entry cannot be created here.");
        CheckName(data);
        if (ResourceTypes.All.First(t => t.Key == _type).Items(data) is null) throw new InvalidOperationException($"This data file has no {_type} section, so it cannot hold a new one.");
        if (_type == "scripts" && data.Code is null || _type == "sounds" && data.EmbeddedAudio is null) throw new InvalidOperationException($"This data file has no section for the content of new {_type}.");
        var name = data.Strings.MakeString(_name, out _);
        switch (_type)
        {
            case "objects":
                _item = new GameMakerGameObject { Name = name };
                data.GameObjects.Add((GameMakerGameObject)_item);
                break;
            case "scripts":
                AddScript(data, name);
                break;
            case "paths":
                _item = new GameMakerPath { Name = name };
                data.Paths.Add((GameMakerPath)_item);
                break;
            case "timelines":
                _item = new GameMakerTimeline { Name = name };
                data.Timelines.Add((GameMakerTimeline)_item);
                break;
            // A redo brings back the same sprite or font with its page and item: the edits after it hold those objects.
            case "sprites":
                if (_newSprite is { Textures: [{ Texture: { } kept }, ..] })
                {
                    SpriteTemplate.PutBack(data, kept);
                    data.Sprites.Add(_newSprite);
                }
                else _newSprite = SpriteTemplate.Create(data, _name);
                _item = _newSprite;
                break;
            case "shaders":
                _item = ShaderTemplate.Create(data, name);
                data.Shaders.Add((GameMakerShader)_item);
                break;
            case "rooms":
                _item = new GameMakerRoom { Name = name, Width = 1024, Height = 768 };
                RoomFormat.Fit(data, (GameMakerRoom)_item);
                data.Rooms.Add((GameMakerRoom)_item);
                break;
            case "fonts":
                if (_item is GameMakerFont && _newFontSheet is { } sheet) SpriteTemplate.PutBack(data, sheet);
                else if (_item is not GameMakerFont) _item = NewFont(data, name);
                data.Fonts.Add((GameMakerFont)_item);
                break;
            case "sequences":
                _item = new GameMakerSequence { Name = name, Tracks = [], Moments = [], BroadcastMessages = [], FunctionIDs = [] };
                data.Sequences.Add((GameMakerSequence)_item);
                break;
            case "animationCurves":
                _item = new GameMakerAnimationCurve { Name = name, Channels = [] };
                data.AnimationCurves.Add((GameMakerAnimationCurve)_item);
                break;
            case "particleSystems":
                _item = new GameMakerParticleSystem { Name = name, Emitters = [] };
                data.ParticleSystems.Add((GameMakerParticleSystem)_item);
                break;
            case "extensions":
                _item = new GameMakerExtension { Name = name, FolderName = data.Strings.MakeString("", out _), ClassName = data.Strings.MakeString("", out _), Version = data.Strings.MakeString("1.0.0", out _), Files = [], Options = [] };
                data.Extensions.Add((GameMakerExtension)_item);
                break;
            default:
                AddSound(data, name);
                break;
        }

        _at = ListOf(data).Count - 1;
    }

    private void AddScript(GameMakerData data, GameMakerString name)
    {
        // Before 2.3 a script is always a function body.
        var global = _global && ScriptCalls.HasFunctions(data);
        var script = new GameMakerScript { Name = name, Code = GameMakerCode.CreateEmptyEntry(data, (global ? "gml_GlobalScript_" : "gml_Script_") + _name) };
        if (global && data.GlobalInitScripts is { } starts)
        {
            _inits = [(starts, new List<GameMakerGlobalInit>(starts))];
#pragma warning disable CA2000 // the list owns the entry
            starts.Add(new GameMakerGlobalInit { Code = script.Code });
#pragma warning restore CA2000
        }

        _item = script;
        data.Scripts.Add(script);
    }

    private void AddSound(GameMakerData data, GameMakerString name)
    {
        // A sound starts as one second of silence (WAV) in its own embedded audio slot, like the library's own import makes it.
        var audio = new GameMakerEmbeddedAudio { Data = WavEdit.Silence(1) };
        data.EmbeddedAudio.Add(audio);
        var sound = new GameMakerSound
        {
            Name = name,
            File = data.Strings.MakeString(_name + ".wav"),
            Type = data.Strings.MakeString(".wav"),
            Volume = 1f,
            Pitch = 1f,
            Preload = true,
            AudioLength = 1f,
            Flags = GameMakerSound.AudioEntryFlags.Regular | GameMakerSound.AudioEntryFlags.IsEmbedded,
            AudioFile = audio,
            AudioID = data.EmbeddedAudio.Count - 1,
        };
        if (data.AudioGroups is { Count: > 0 })
        {
            sound.AudioGroup = data.AudioGroups[0];
            sound.GroupID = 0;
        }

        _item = sound;
        data.Sounds.Add(sound);
    }

    private void Remove(GameMakerData data)
    {
        if (!Deletable.Contains(_type) && !IsTableEntry(_type)) throw new InvalidOperationException($"A {_type} entry cannot be deleted here.");
        var list = ListOf(data);
        _at = list.FindIndex(i => ResourceTypes.NameOf(i) == _name);
        if (_at < 0 && _type == "functions")
        {
            _item = null; // an edit before this one took the last use out, and the entry with it
            return;
        }

        if (_at < 0) throw new InvalidOperationException($"'{_name}' was not found in {_type}.");
        _item = list[_at];
        _audioRemoved = false;
        if (_item is GameMakerVariable or GameMakerFunction && FreshUsages(data, _item) > 0)
            throw new InvalidOperationException($"'{_name}' is still used by code, so its table entry stays.");
        if (_item is GameMakerGameObject owner)
        {
            // A collision event names its partner by position in the object list: the events after the removed entry move up by one, and an event that aims at it blocks the delete.
            var index = (uint)_at;
            DropCollisionsAimedAt(data, index);
            var collisions = data.GameObjects.SelectMany(o => o.Events[(int)EventType.Collision]).ToList();
            _shifted = [.. collisions.Where(e => e.EventSubtype > index)];
            foreach (var shifted in _shifted) shifted.EventSubtype--;
            var leaving = owner.Events.SelectMany(e => e).ToHashSet();
            foreach (var code in leaving.SelectMany(e => e.Actions).Select(a => a.CodeId).OfType<GameMakerCode>().Distinct().ToList()) DropUnheld(data, code, leaving);
        }
        else if (_item is GameMakerScript { Code: { } own })
        {
            if (own.ParentEntry is { } parent && data.Code.Contains(parent)) throw new InvalidOperationException($"'{_name}' is a function in the code of '{parent.Name?.Content}': delete it from the Functions list.");
            // The functions the script declares go with it: their code, their scripts and their entries in the function list.
            HashSet<GameMakerCode> inner = [.. own.ChildEntries];
            var names = inner.Select(c => c.Name?.Content).ToHashSet(StringComparer.Ordinal);
            var leaving = data.Scripts.Where(s => s is not null && (ReferenceEquals(s, _item) || s.Name?.Content is { } n && LeavingScripts?.Contains(n) == true)).Select(s => s.Code).OfType<GameMakerCode>().ToHashSet();
            var caller = _force ? null : data.Code.FirstOrDefault(c => c is not null && !leaving.Contains(c.ParentEntry ?? c) && c.Instructions.Any(i => i.ValueFunction?.Name?.Content is { } called && names.Contains(called)));
            if (caller is not null) throw new CodeUseException($"'{_name}' has a function that the code of '{caller.Name?.Content}' calls: change that code first, or allow risky actions in Settings > Advanced to delete it anyway.");
            if (LeavingScripts?.Count > 1) _force = true; // checked: the journal replays the delete without the group's list of leaving scripts
            (_scripts, _functions) = ([.. data.Scripts], [.. data.Functions ?? []]);
            HashSet<GameMakerFunction> used = [.. ScriptCalls.UsedBy(own), .. _functions.Where(f => f?.Name?.Content is { } n && (n == _name || n == own.Name?.Content))];
            // The start and end script lists point at the code of a script; an entry left behind would name code that is no longer in the file.
            _inits = [.. new[] { data.GlobalInitScripts, data.GameEndScripts }.OfType<IList<GameMakerGlobalInit>>().Select(l => (l, new List<GameMakerGlobalInit>(l)))];
            foreach (var (live, _) in _inits)
                foreach (var entry in live.Where(g => ReferenceEquals(g.Code, own)).ToList()) live.Remove(entry);
            Drop(data, own);
            foreach (var code in inner) Drop(data, code);
            list.RemoveAt(_at);
            list.RemoveAll(s => s is GameMakerScript { Code: { } code } && inner.Contains(code));
            Sync(data, list);
            ScriptCalls.DropUnused(data, used);
            return;
        }
        else if (_item is GameMakerSound { AudioFile: { } audio } sound
            && !data.Sounds.Any(s => s is not null && !ReferenceEquals(s, sound) && (ReferenceEquals(s.AudioFile, audio) || (s.AudioFile is null && s.AudioID >= 0 && s.GroupID == data.GetBuiltinSoundGroupID()))))
        {
            // The embedded audio only this sound plays goes with it, so a deleted sound leaves no dead bytes in the file; undo puts the whole audio list back.
            // A main group sound that names its entry by number only (a broken link the repair fixes) would point at the wrong audio afterwards, so then nothing moves.
            data.EmbeddedAudio.Remove(audio);
            _audioRemoved = true;
            RenumberAudio(data);
        }

        list.RemoveAt(_at);
        Sync(data, list);
        if (_item is not GameMakerExtension extension) return;
        _functions = [.. data.Functions ?? []];
        var gone = extension.Files.SelectMany(ExtensionListCommand.CalledNames).ToHashSet(StringComparer.Ordinal);
        ScriptCalls.DropUnused(data, [.. _functions.Where(f => f?.Name?.Content is { } name && gone.Contains(name))]);
    }

    // Sounds of the main audio group keep the number of their entry next to the entry itself, and the library reads that number: it follows the list.
    private static void RenumberAudio(GameMakerData data)
    {
        Dictionary<GameMakerEmbeddedAudio, int> at = new(ReferenceEqualityComparer.Instance);
        foreach (var (i, entry) in (data.EmbeddedAudio ?? []).Index())
            if (entry is not null) at.TryAdd(entry, i);
        foreach (var sound in data.Sounds)
            if (sound?.AudioFile is { } audio && at.TryGetValue(audio, out var index)) sound.AudioID = index;
    }

    // The group drops the cached index after each step that can change references, so it is current here and one build serves every entry of a delete group.
    private static int FreshUsages(GameMakerData data, object item) => ReferenceCache.Of(data).Get(data).FindUsages(item).Count;

    // A function or variable entry is only ever a target: taking it out leaves every other use in the index as it was.
    public override bool KeepsReferences => _operation == Delete && _type is "functions" or "variables";

    // Events that aim at the removed object would point at the next object, or past the end of the list. Forced, they are removed with their code (undo puts the lists back).
    private void DropCollisionsAimedAt(GameMakerData data, uint index)
    {
        var aimed = data.GameObjects.Select(o => o.Events[(int)EventType.Collision]).Where(l => l.Any(e => e.EventSubtype == index)).ToList();
        if (aimed.Count == 0) return;
        if (!_force) throw new RiskyRefusalException("risky.collisionTitle", "risky.collision", $"'{_name}' is the partner of a collision event: remove those events first.");
        _collisionLists = [.. aimed.Select(l => (l, new List<GameMakerGameObject.Event>(l)))];
        foreach (var list in aimed)
            foreach (var doomed in list.Where(e => e.EventSubtype == index).ToList())
            {
                foreach (var code in doomed.Actions.Select(a => a.CodeId).OfType<GameMakerCode>().ToList()) DropUnheld(data, code, new HashSet<GameMakerGameObject.Event> { doomed });
                list.Remove(doomed);
            }
    }

    // Code another event or script still runs stays: taking it out would leave a reference the file cannot be saved with.
    private static void DropUnheld(GameMakerData data, GameMakerCode code, IReadOnlySet<GameMakerGameObject.Event> leaving)
    {
        if (!CodeHolders.HeldOutside(data, code, leaving)) Drop(data, code);
    }

    private static void Drop(GameMakerData data, GameMakerCode code)
    {
        data.Code.Remove(code);
        if (data.CodeLocals is { } locals && locals.FirstOrDefault(x => x?.Name == code.Name) is { } entry) locals.Remove(entry);
    }

    // A new font holds the printable ASCII characters and a blank sheet of its own, so replacing it from a font file draws them at once. 256 by 128
    // holds them at size 12 for common fonts; a bigger size grows the sheet when it is drawn.
    private GameMakerFont NewFont(GameMakerData data, GameMakerString name)
    {
        var font = new GameMakerFont { Name = name, DisplayName = data.Strings.MakeString("Arial", out _), EmSize = 12, ScaleX = 1, ScaleY = 1, RangeStart = 32, RangeEnd = 127, AntiAliasing = 1, Charset = 1 };
        for (var c = 32; c < 127; c++) font.Glyphs.Add(new GameMakerFont.Glyph { Character = (ushort)c });
        if (data.EmbeddedTextures.Any(t => !t.TextureExternal))
        {
            using var blank = new ImageMagick.MagickImage(ImageMagick.MagickColors.Transparent, 256, 128);
            font.Texture = _newFontSheet = SpriteTemplate.AddItem(data, blank);
        }

        return font;
    }

    public override void Revert(GameMakerData data)
    {
        if (_code is null) throw new InvalidOperationException("The edit was never applied.");
        if (_item is null) return;
        var list = ListOf(data);
        if (_operation == New && _newSprite is { Textures: [{ Texture: { } item }, ..] }) SpriteTemplate.RemoveItem(data, item);
        if (_operation == New && _newFontSheet is { } sheet) SpriteTemplate.RemoveItem(data, sheet);

        if (_operation == New)
        {
            list.Remove(_item);
            foreach (var (live, before) in _inits ?? []) Refill(live, before);
        }
        else
        {
            foreach (var shifted in _shifted ?? []) shifted.EventSubtype++;
            foreach (var (live, before) in _collisionLists ?? []) Refill(live, before);
            foreach (var (live, before) in _inits ?? []) Refill(live, before);
            if (_scripts is null) list.Insert(_at, _item);
        }
        Sync(data, list);
        if (_scripts is not null) Refill(data.Scripts, _scripts);
        if (_functions is not null && data.Functions is { } functions) Refill(functions, _functions);
        if (data.Code is { } codes) Refill(codes, _code);
        if (_audio is not null && data.EmbeddedAudio is { } sounds) Refill(sounds, _audio);
        if (_audioRemoved) RenumberAudio(data);
        if (_locals is not null && data.CodeLocals is { } locals) Refill(locals, _locals);
    }

    // The typed lists hold the entries; this view is a copy, so a change goes back through the typed list.
    private List<object> ListOf(GameMakerData data) => [.. (ResourceTypes.All.First(t => t.Key == _type).Items(data) ?? [])];

    private void Sync(GameMakerData data, List<object> list)
    {
        switch (_type)
        {
            case "objects": Replace(data.GameObjects, list); break;
            case "sprites": Replace(data.Sprites, list); break;
            case "sounds": Replace(data.Sounds, list); break;
            case "paths": Replace(data.Paths, list); break;
            case "scripts": Replace(data.Scripts, list); break;
            case "shaders": Replace(data.Shaders, list); break;
            case "fonts": Replace(data.Fonts, list); break;
            case "timelines": Replace(data.Timelines, list); break;
            case "rooms": Replace(data.Rooms, list); break;
            case "animationCurves": Replace(data.AnimationCurves, list); break;
            case "sequences": Replace(data.Sequences, list); break;
            case "particleSystems": Replace(data.ParticleSystems, list); break;
            case "tileSets": Replace(data.Backgrounds, list); break;
            case "extensions": Replace(data.Extensions, list); break;
            case "functions": Replace(data.Functions, list); break;
            case "variables": Replace(data.Variables, list); break;
            default: throw new InvalidOperationException($"Unknown type {_type}.");
        }
    }

    private static void Replace<T>(IList<T>? target, List<object> items)
    {
        if (target is null) return;
        target.Clear();
        foreach (var item in items) target.Add((T)item);
    }

    private static void Refill<T>(IList<T> list, List<T> items)
    {
        list.Clear();
        foreach (var item in items) list.Add(item);
    }
}
