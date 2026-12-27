using G3MLib.Analyzer.Decompiler;
using G3MLib.DataFile;
using G3MLib.DataFile.Compiler;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.References;
using G3MStudio.Core.Localization;

namespace G3MStudio.Core.Workspace;

/// <summary>
/// An edit that knows its inverse and can be rebuilt from <see cref="Args"/>, so the journal can replay it after a crash.
/// </summary>
public abstract class EditCommand
{
    public DateTimeOffset Time { get; } = DateTimeOffset.Now;

    /// <summary>Stable name written to the journal.</summary>
    public abstract string Kind { get; }

    /// <summary>Editor the history list groups the command under.</summary>
    public abstract string Editor { get; }

    public abstract IReadOnlyDictionary<string, string> Args { get; }

    /// <summary>Project resources this edit changes, so autosave writes only those. Null means unknown: the whole project is refreshed.</summary>
    public virtual IReadOnlyList<ProjectTouch>? Touches => null;

    /// <summary>True when applying or reverting this edit leaves the reverse reference index valid, so the history keeps the cached one (a rename changes only the text of strings).</summary>
    public virtual bool KeepsReferences => false;

    /// <summary>
    /// The owners (resources of a data file list, or sections) this edit changed in place, read after <see cref="Apply"/> and after <see cref="Revert"/>,
    /// so the reference index scans only those. Null means unknown: the index is built again.
    /// </summary>
    public virtual IReadOnlyList<object>? ChangedOwners => null;

    /// <summary>False when this edit cannot add, remove, move or rename an entry of the Explorer, so the Explorer need not read every name again.</summary>
    public virtual bool ChangesNames => true;

    /// <summary>True when this edit cannot change a function, variable or code entry, so the shared decompile context stays valid; rebuilding it costs a read of every function and variable.</summary>
    public virtual bool KeepsDecompileContext => false;

    /// <summary>Memory this command keeps for undo, by estimate: the journal arguments, plus any picture or audio it holds. Read once, when the history records it.</summary>
    public virtual long RetainedBytes => Args.Sum(a => 2L * a.Value.Length);

    public abstract void Apply(GameMakerData data);

    public abstract void Revert(GameMakerData data);

    /// <summary>What <see cref="RoomFormat.ListFirstInstances"/> changed after this edit, for undo; the history keeps it here.</summary>
    internal (GameMakerRoom Room, GameMakerRoom.InstanceIDList? Before)? ListedInstances { get; set; }

    /// <summary>Every kind a command class writes to the journal, found from the classes' Name constants.</summary>
    public static IReadOnlyList<string> Kinds { get; } =
    [
        .. typeof(EditCommand).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && t.IsSubclassOf(typeof(EditCommand)))
            .Select(t => t.GetField("Name", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly)?.GetRawConstantValue() as string ?? "")
            .Order(StringComparer.Ordinal),
    ];

    public static EditCommand Create(string kind, IReadOnlyDictionary<string, string> args) => kind switch
    {
        RenameResourceCommand.Name => new RenameResourceCommand(args["type"], args["old"], args["new"], args.GetValueOrDefault("strings") != "0"),
        RenameResourcesCommand.Name => RenameResourcesCommand.FromArgs(args),
        RenameNameCommand.Name => new RenameNameCommand(args["what"], args["old"], args["new"]),
        EditCodeCommand.Name => new EditCodeCommand(args["entry"], args["text"]),
        SetPropertyCommand.Name => new SetPropertyCommand(args["type"], args["name"], args["path"], args["text"]),
        ListEntryCommand.Name => ListEntryCommand.FromArgs(args),
        ExtensionListCommand.Name => ExtensionListCommand.FromArgs(args),
        RoomInstanceCommand.Name => RoomInstanceCommand.FromArgs(args),
        RoomTileCommand.Name => RoomTileCommand.FromArgs(args),
        RoomCreationCodeCommand.Name => RoomCreationCodeCommand.FromArgs(args),
        CodeEntryCommand.Name => CodeEntryCommand.FromArgs(args),
        GroupCommand.Name => GroupCommand.FromArgs(args),
        RoomLayerCommand.Name => RoomLayerCommand.FromArgs(args),
        RoomCreationOrderCommand.Name => RoomCreationOrderCommand.FromArgs(args),
        PathPointsCommand.Name => PathPointsCommand.FromArgs(args),
        PathEditCommand.Name => PathEditCommand.FromArgs(args),
        TileAnimationCommand.Name => TileAnimationCommand.FromArgs(args),
        TextureGroupMoveCommand.Name => TextureGroupMoveCommand.FromArgs(args),
        AudioGroupMoveCommand.Name => AudioGroupMoveCommand.FromArgs(args),
        ImportMaskCommand.Name => ImportMaskCommand.FromArgs(args),
        EditStringCommand.Name => EditStringCommand.FromArgs(args),
        GroupListCommand.Name => GroupListCommand.FromArgs(args),
        StringAddCommand.Name => StringAddCommand.FromArgs(args),
        StringDeleteCommand.Name => StringDeleteCommand.FromArgs(args),
        TimelineMomentCommand.Name => TimelineMomentCommand.FromArgs(args),
        ObjectEventCommand.Name => ObjectEventCommand.FromArgs(args),
        ObjectEventCopyCommand.Name => ObjectEventCopyCommand.FromArgs(args),
        ObjectEventOrderCommand.Name => ObjectEventOrderCommand.FromArgs(args),
        ObjectEventRetypeCommand.Name => ObjectEventRetypeCommand.FromArgs(args),
        TimelineShiftCommand.Name => TimelineShiftCommand.FromArgs(args),
        SequenceEventCommand.Name => SequenceEventCommand.FromArgs(args),
        TimelineMomentCopyCommand.Name => TimelineMomentCopyCommand.FromArgs(args),
        ObjectParentCommand.Name => ObjectParentCommand.FromArgs(args),
        ResourceListCommand.Name => ResourceListCommand.FromArgs(args),
        ResourceMoveCommand.Name => ResourceMoveCommand.FromArgs(args),
        VariableCountsCommand.Name => VariableCountsCommand.FromArgs(args),
        RepairDataCommand.Name => RepairDataCommand.FromArgs(args),
        ReplaceAudioCommand.Name => ReplaceAudioCommand.FromArgs(args),
        ReplacePageCommand.Name => ReplacePageCommand.FromArgs(args),
        ReplaceItemCommand.Name => ReplaceItemCommand.FromArgs(args),
        RoomOrderCommand.Name => RoomOrderCommand.FromArgs(args),
        CopyPropertiesCommand.Name => CopyPropertiesCommand.FromArgs(args),
        CloneResourceCommand.Name => CloneResourceCommand.FromArgs(args),
        UnsharePicturesCommand.Name => UnsharePicturesCommand.FromArgs(args),
        ClearReferencesCommand.Name => ClearReferencesCommand.FromArgs(args),
        CopyResourcesCommand.Name => CopyResourcesCommand.FromArgs(args),
        YyImportCommand.Name => YyImportCommand.FromArgs(args),
        FrameOwnPictureCommand.Name => FrameOwnPictureCommand.FromArgs(args),
        SpriteFromAreaCommand.Name => SpriteFromAreaCommand.FromArgs(args),
        TextureFitCommand.Name => TextureFitCommand.FromArgs(args),
        PageResizeCommand.Name => PageResizeCommand.FromArgs(args),
        FramesFitCommand.Name => FramesFitCommand.FromArgs(args),
        FontSheetShiftCommand.Name => FontSheetShiftCommand.FromArgs(args),
        FramesImportCommand.Name => FramesImportCommand.FromArgs(args),
        FontGlyphCommand.Name => FontGlyphCommand.FromArgs(args),
        FontKerningCommand.Name => FontKerningCommand.FromArgs(args),
        EntryScriptsCommand.Name => EntryScriptsCommand.FromArgs(args),
        EditAssemblyCommand.Name => EditAssemblyCommand.FromArgs(args),
        PhysicsVertexCommand.Name => PhysicsVertexCommand.FromArgs(args),
        ParticleEmitterCommand.Name => ParticleEmitterCommand.FromArgs(args),
        SequenceTrackCommand.Name => SequenceTrackCommand.FromArgs(args),
        SequenceKeyframeCommand.Name => SequenceKeyframeCommand.FromArgs(args),
        CurvePointCommand.Name => CurvePointCommand.FromArgs(args),
        TimelineActionCommand.Name => TimelineActionCommand.FromArgs(args),
        RoomTilesCommand.Name => RoomTilesCommand.FromArgs(args),
        UiLayerCommand.Name => UiLayerCommand.FromArgs(args),
        RoomElementCommand.Name => RoomElementCommand.FromArgs(args),
        RecalcMaskCommand.Name => RecalcMaskCommand.FromArgs(args),
        SpriteMaskCommand.Name => SpriteMaskCommand.FromArgs(args),
        MaskResizeCommand.Name => MaskResizeCommand.FromArgs(args),
        SpriteOriginCommand.Name => SpriteOriginCommand.FromArgs(args),
        NineSliceCommand.Name => NineSliceCommand.FromArgs(args),
        FontReplaceCommand.Name => FontReplaceCommand.FromArgs(args),
        ImageEditCommand.Name => ImageEditCommand.FromArgs(args),
        FrameReorderCommand.Name => FrameReorderCommand.FromArgs(args),
        IncludedPictureCommand.Name => IncludedPictureCommand.FromArgs(args),
        IncludedTextCommand.Name => IncludedTextCommand.FromArgs(args),
        IncludedAudioCommand.Name => IncludedAudioCommand.FromArgs(args),
        ReplaceEmbeddedAudioCommand.Name => ReplaceEmbeddedAudioCommand.FromArgs(args),
        FrameListCommand.Name => new FrameListCommand(args["sprite"], args["operation"], int.Parse(args["frame"], System.Globalization.CultureInfo.InvariantCulture), args.ContainsKey("force")),
        ReplaceFrameCommand.Name => new ReplaceFrameCommand(args["sprite"], int.Parse(args["frame"], System.Globalization.CultureInfo.InvariantCulture), Convert.FromBase64String(args["picture"])),
        _ => throw new InvalidDataException($"Unknown edit command '{kind}'."),
    };
}

/// <summary>A project resource an edit changes: a G3MLib modding resource type and a name, or null for the whole type file.</summary>
public sealed record ProjectTouch(string Type, string? Name);

/// <summary>
/// Renames an asset and every name that embeds it, through G3MLib's rename service. The service renames the string entry of the name, so code string literals
/// equal to the old name follow it; with <paramref name="renameStrings"/> off those literals are first moved to an entry of their own and keep the old text.
/// </summary>
public sealed partial class RenameResourceCommand(string type, string oldName, string newName, bool renameStrings = true) : EditCommand
{
    public const string Name = "rename";

    private RenameChangeSet? _changes;
    private readonly LiteralDetacher _literals = new();

    public override string Kind => Name;

    public override string Editor => "explorer";

    public override IReadOnlyDictionary<string, string> Args { get; } = new Dictionary<string, string> { ["type"] = type, ["old"] = oldName, ["new"] = newName }
        .Concat(renameStrings ? [] : [new KeyValuePair<string, string>("strings", "0")]).ToDictionary();

    private IReadOnlyList<ProjectTouch>? _touches;

    public override IReadOnlyList<ProjectTouch>? Touches => _touches;

    // Moved literals leave the cached index pointing at the old entry.
    public override bool KeepsReferences => !_literals.Moved;

    public override void Apply(GameMakerData data)
    {
        var resource = ResourceTypes.All.FirstOrDefault(t => t.Key == type)?.Items(data)?.OfType<GameMakerNamedResource>().FirstOrDefault(r => ResourceTypes.NameOf(r) == oldName)
            ?? throw new InvalidOperationException($"'{oldName}' was not found in {type}.");
        // The history drops the cached index after every edit but a rename, so it is never stale here.
        var index = ReferenceCache.Of(data).Get(data);
        _literals.Reattach(data);
        if (!renameStrings) _literals.Detach(data, resource, oldName, index);
        try
        {
            _changes = RenameService.RenameResource(data, resource, newName, index);
        }
        catch
        {
            _literals.Reattach(data);
            throw;
        }

        _touches = ProjectTouches(_changes, index.FindUsages(resource), _changes.Uses, index);
    }

    public override void Revert(GameMakerData data)
    {
        _changes?.Undo();
        _literals.Reattach(data);
    }
}

/// <summary>
/// Replaces the GML of a code entry. The macros other entries declared (see <see cref="MacroRegistry"/>) are expanded in it, and the ones it declares are remembered for them.
/// A plain script whose new text declares functions becomes a global script (see <see cref="ScriptCalls.MakeGlobal"/>), and code that called a function of the text before it existed is compiled again.
/// Undo puts back the instructions and the code, script and function lists as they were.
/// </summary>
public sealed class EditCodeCommand(string entry, string text) : EditCommand
{
    public const string Name = "code";

    private Snapshot? _before;
    private (IReadOnlyDictionary<string, string>? Macros, bool Set) _macros;
    private List<object>? _owners;
    private Action? _unmakeGlobal;
    private readonly List<EditCodeCommand> _callers = [];
    private bool _again; // the entry's own code compiled once more: it brings nothing new to follow
    private List<(GameMakerCode Code, GameMakerInstruction Instruction, GameMakerFunction Before)> _relinked = [];

    public override string Kind => Name;

    public override string Editor => "code";

    public override IReadOnlyDictionary<string, string> Args { get; } = new Dictionary<string, string> { ["entry"] = entry, ["text"] = text };

    public override long RetainedBytes => base.RetainedBytes + _callers.Sum(c => c.RetainedBytes);

    /// <summary>The entry's name since the last apply made its plain script a global one, or null.</summary>
    public string? GlobalEntry { get; private set; }

    /// <summary>The other entries the last apply compiled or linked again; their text did not change.</summary>
    public IEnumerable<string> Recompiled => _relinked.Select(r => r.Code.Name.Content ?? "").Concat(_callers.Select(c => c.Args["entry"])).Distinct();

    public override IReadOnlyList<ProjectTouch>? Touches => GlobalEntry is not null || _callers.Count > 0 ? null :
        [new("CodeEntries", entry), .. _relinked.Select(r => r.Code.Name.Content).Distinct().Select(n => new ProjectTouch("CodeEntries", n)), new("Strings", null), new("Variables", null), new("Functions", null)];

    public override IReadOnlyList<object>? ChangedOwners => _owners;

    public override void Apply(GameMakerData data)
    {
        var code = data.Code.ByName(entry) ?? throw new InvalidOperationException($"Code entry '{entry}' was not found.");
        var owners = OwnersOf(data, code);
        var before = new Snapshot(data, code);
        _callers.Clear();
        _unmakeGlobal = _again ? null : ScriptCalls.MakeGlobal(data, code, text);
        GlobalEntry = _unmakeGlobal is null ? null : code.Name.Content;
        var used = ScriptCalls.UsedBy(code);
        var registry = MacroRegistry.Of(data);
        Dictionary<string, string> own;
        try
        {
            var group = ScriptCalls.ImportGroup(data);
            group.QueueReplace(code, text);
            // The compile adds the macros this text declares itself; the ones of the other entries come from the registry, and the text's own declaration wins.
            var scan = new CompileGroup(data, group.GlobalContext);
            scan.AddMacros(text);
            own = scan.Macros;
            foreach (var (name, value) in registry.Table(entry))
                if (!own.ContainsKey(name)) group.Macros[name] = value;
            var result = group.Import(throwOnFailedCompile: false);
            if (!result.Successful) throw CodeCompileException.From(entry, result);
            if (ScriptCalls.DeclaresItself(code)) throw new InvalidOperationException(Localizer.Current.Format("codeText.scriptDeclaresItself", ("name", entry["gml_Script_".Length..])));
        }
        catch
        {
            before.Restore();
            _unmakeGlobal?.Invoke();
            (_unmakeGlobal, GlobalEntry) = (null, null);
            throw;
        }

        _before = before;
        _macros = (registry.Set(entry, GlobalEntry is null ? own : null), true);
        if (GlobalEntry is not null) registry.Set(GlobalEntry, own);
        owners.AddRange(OwnersOf(data, code));
        _relinked = ScriptCalls.Relink(data, code);
        owners.AddRange(_relinked.Select(r => r.Code).Distinct());
        ScriptCalls.DropUnused(data, used);
        if (!_again) RecompileCallers(data, ScriptCalls.EarlyCallers(data, code), _callers);
        _owners = GlobalEntry is not null || _callers.Count > 0 ? null : owners;
    }

    /// <summary>Compiles entries again from their own code and adds the edits to <paramref name="done"/>, for undo. An entry that cannot be read or compiled stays as it is.</summary>
    internal static void RecompileCallers(GameMakerData data, List<string> entries, List<EditCodeCommand> done)
    {
        foreach (var name in entries)
        {
            try
            {
                var edit = new EditCodeCommand(name, CodeText.Decompile(data, name)) { _again = true };
                edit.Apply(data);
                edit.KeepMacros(data);
                done.Add(edit);
            }
            catch (Exception e) when (e is InvalidOperationException or DecompilerException or ArgumentException or NullReferenceException or IndexOutOfRangeException)
            {
                // The call stays what it was before this edit.
            }
        }
    }

    /// <summary>Remembers the macros the entry had: a text read from the file has none in it.</summary>
    internal void KeepMacros(GameMakerData data) => MacroRegistry.Of(data).Set(GlobalEntry ?? entry, _macros.Macros);

    // What a compile changes in place: the entry and its child entries, their locals, and the scripts and global init entries that point at them.
    // Entries, scripts and functions it adds or removes are found by the index itself.
    private static List<object> OwnersOf(GameMakerData data, GameMakerCode code)
    {
        HashSet<GameMakerCode> codes = [code, .. code.ChildEntries];
        List<object> owners = [.. codes];
        if (data.CodeLocals is { } locals)
            foreach (var c in codes)
                if (locals.For(c) is { } own) owners.Add(own);
        owners.AddRange(data.Scripts.Where(s => s?.Code is { } c && codes.Contains(c)));
        owners.AddRange(data.GlobalInitScripts.Where(g => g?.Code is { } c && codes.Contains(c)));
        return owners;
    }

    public override void Revert(GameMakerData data)
    {
        for (var i = _callers.Count - 1; i >= 0; i--) _callers[i].Revert(data);
        foreach (var (_, instruction, function) in _relinked) instruction.ValueFunction = function;
        _before?.Restore();
        _unmakeGlobal?.Invoke();
        _unmakeGlobal = null;
        if (_macros.Set && GlobalEntry is not null) MacroRegistry.Of(data).Set(GlobalEntry, null);
        if (_macros.Set) MacroRegistry.Of(data).Set(entry, _macros.Macros);
        _macros = default;
    }

    internal sealed class Snapshot
    {
        private readonly GameMakerData _data;
        private readonly List<GameMakerCode> _codeList, _children;
        private readonly List<GameMakerScript> _scripts;
        private readonly List<GameMakerFunction> _functions;
        private readonly GameMakerCode _root;
        private readonly List<(GameMakerCode Code, List<GameMakerInstruction> Instructions, uint Length, uint Offset, uint Locals, ushort Arguments)> _entries;

        public Snapshot(GameMakerData data, GameMakerCode root)
        {
            _data = data;
            _root = root;
            _codeList = [.. data.Code];
            _scripts = [.. data.Scripts];
            _functions = [.. data.Functions];
            _children = [.. root.ChildEntries];
            _entries = [.. _children.Prepend(root).Select(c => (c, new List<GameMakerInstruction>(c.Instructions), c.Length, c.Offset, c.LocalsCount, c.ArgumentsCount))];
        }

        public void Restore()
        {
            Refill(_data.Code, _codeList);
            Refill(_data.Scripts, _scripts);
            Refill(_data.Functions, _functions);
            _root.ChildEntries = [.. _children];
            foreach (var (code, instructions, length, offset, locals, arguments) in _entries)
            {
                code.Instructions.Clear();
                code.Instructions.AddRange(instructions);
                (code.Length, code.Offset, code.LocalsCount, code.ArgumentsCount) = (length, offset, locals, arguments);
            }
        }

        private static void Refill<T>(IList<T> list, List<T> items)
        {
            list.Clear();
            foreach (var item in items) list.Add(item);
        }
    }
}

/// <summary>Sets one property of a resource (or of the general info or options) from text. Undo puts back the old value, the old string table entry included.</summary>
public sealed class SetPropertyCommand(string type, string name, string path, string text) : EditCommand
{
    /// <summary>
    /// The edit of one property grid row. A sprite size or margin also changes the size its collision masks must have,
    /// so the masks that no longer fit are rebuilt in the same step; otherwise the file could not be saved.
    /// </summary>
    public static EditCommand ForGrid(string type, string name, string path, string text) =>
        type == "sprites" && path is "Width" or "Height" or "MarginLeft" or "MarginRight" or "MarginTop" or "MarginBottom"
            ? new GroupCommand([new SetPropertyCommand(type, name, path, text), new RecalcMaskCommand(name, onlyMisfits: true)])
            : new SetPropertyCommand(type, name, path, text);

    public const string Name = "property";

    private object? _before;
    private bool _addedStrings;
    private IReadOnlyList<ProjectTouch>? _touches;
    private object[]? _owners;

    public override string Kind => Name;

    public override string Editor => type;

    public override IReadOnlyDictionary<string, string> Args { get; } = new Dictionary<string, string> { ["type"] = type, ["name"] = name, ["path"] = path, ["text"] = text };

    public override IReadOnlyList<ProjectTouch>? Touches => _touches;

    public override IReadOnlyList<object>? ChangedOwners => _owners;

    public override bool ChangesNames => _addedStrings || type == "strings" || path.Contains("Name", StringComparison.Ordinal); // a string entry is listed under its text

    public override bool KeepsDecompileContext => !ChangesNames && type is "sprites" or "sounds" or "fonts" or "paths" or "timelines" or "objects" or "rooms" or "sequences" or "animationCurves" or "tileSets" or "particleSystems";

    public override void Apply(GameMakerData data)
    {
        var root = PropertyModel.FindRoot(data, type, name) ?? throw new InvalidOperationException($"'{name}' was not found in {type}.");
        _before = PropertyModel.ReadRaw(root, path);
        var strings = data.Strings?.Count;
        try
        {
            PropertyModel.Set(data, root, path, text);
            _addedStrings = data.Strings?.Count != strings;
        }
        catch (Exception e) when (e is FormatException or OverflowException or ArgumentException or InvalidCastException)
        {
            throw new InvalidOperationException($"'{text}' does not fit {path}.", e);
        }

        // The root is a resource of a list or a section, and nothing outside it changes: a string the value needed is added to the list, which the index finds
        _owners = [root];
        var types = RenameResourceCommand.ProjectTypes(root);
        _touches = types is null ? null : [.. types.Select(t => new ProjectTouch(t, RenameResourceCommand.WholeFile.Contains(t) ? null : name)), new ProjectTouch("Strings", null)];
    }

    public override void Revert(GameMakerData data)
    {
        if (PropertyModel.FindRoot(data, type, name) is { } root) PropertyModel.WriteRaw(root, path, _before);
    }
}
