using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.References;

namespace G3MStudio.Core.Workspace;

/// <summary>
/// Copies a resource under a new name inside the data file with the library clone: the copy owns its events, layers, frames and code entries. Undo removes it again.
/// The copy shares the texture page items of the source until <see cref="UnsharePicturesCommand"/> gives it pixels of its own.
/// </summary>
public sealed class CloneResourceCommand(string type, string source, string copy) : EditCommand
{
    public const string Name = "cloneResource";

    private ResourceClone? _clone;
    private EditCommand? _script;
    private List<GameMakerString> _strings = [];
    private List<GameMakerVariable> _variables = [];
    private List<GameMakerScript> _scripts = [];

    public override string Kind => Name;

    public override string Editor => type;

    public override IReadOnlyDictionary<string, string> Args { get; } = new Dictionary<string, string> { ["type"] = type, ["source"] = source, ["copy"] = copy };

    public override IReadOnlyList<ProjectTouch>? Touches => null; // the copy adds code entries, locals, strings and instance ids besides the resource

    public static CloneResourceCommand FromArgs(IReadOnlyDictionary<string, string> a) => new(a["type"], a["source"], a["copy"]);

    public override void Apply(GameMakerData data)
    {
        var from = ResourceTypes.Find(data, ResourceTypes.KeyOf(type, source)) as GameMakerNamedResource ?? throw new InvalidOperationException($"'{source}' was not found in {type}.");
        // The library copies the code of a global script as it is, so the copy would declare the functions of the source again and the game would not start.
        if (from is GameMakerScript { Code: { } code } script && ScriptCalls.IsGlobal(script))
        {
            var duplicate = ScriptCalls.Duplicate(data, source, code, copy);
            var before = data.Strings.Concat<object>(data.Variables).ToHashSet(ReferenceEqualityComparer.Instance);
            duplicate.Apply(data);
            _script = duplicate;
            (_strings, _variables) = ([.. data.Strings.Where(s => !before.Contains(s))], [.. data.Variables.Where(v => !before.Contains(v))]);
            return;
        }

        var old = (data.Code ?? []).Concat<object>(data.Functions ?? []).ToHashSet(ReferenceEqualityComparer.Instance);
        try
        {
            _clone = ResourceCloneService.Clone(data, from, copy);
            if (data.Code is null || data.Functions is null) return; // a file without code
            foreach (var added in data.Code.Where(c => !old.Contains(c) && c.ChildEntries.Count > 0).ToList()) OwnFunctions(data, added);
            ScriptCalls.DropUnused(data, [.. data.Functions.Where(f => !old.Contains(f))]);
        }
        catch (Exception e) when (e is RenameException or NotSupportedException)
        {
            throw new InvalidOperationException(e.Message, e);
        }
    }

    // G3MLib 1.1.10 copies the functions inside the code but leaves the copy calling those of the source, and gives them no script entry, without which the game stops at its start.
    private void OwnFunctions(GameMakerData data, GameMakerCode code)
    {
        var from = code.Instructions.Where(i => i.Kind != GameMakerInstruction.Opcode.Call && i.ValueFunction is not null).Select(i => data.Code.ByName(i.ValueFunction.Name.Content ?? "")?.ParentEntry)
            .FirstOrDefault(p => p is not null && p != code && p.Instructions.Select(i => i.ValueFunction).SequenceEqual(code.Instructions.Select(i => i.ValueFunction)));
        if (from is null) return;
        var names = new Dictionary<string, GameMakerFunction>(StringComparer.Ordinal);
        foreach (var (theirs, ours) in from.ChildEntries.Zip(code.ChildEntries))
        {
            if (theirs.Name.Content is { } name && data.Functions.ByName(ours.Name.Content ?? "") is { } function) names[name] = function;
            if (data.Scripts.FirstOrDefault(s => s?.Code == theirs) is not { } script || data.Scripts.Any(s => s?.Code == ours)) continue;
            _scripts.Add(new GameMakerScript { Name = ours.Name, Code = ours, IsConstructor = script.IsConstructor });
            data.Scripts.Add(_scripts[^1]);
        }

        foreach (var instruction in code.ChildEntries.Prepend(code).SelectMany(c => c.Instructions))
            if (instruction.ValueFunction?.Name?.Content is { } called && names.TryGetValue(called, out var own)) instruction.ValueFunction = own;
    }

    public override void Revert(GameMakerData data)
    {
        foreach (var added in _scripts) data.Scripts.Remove(added);
        _scripts = [];
        _script?.Revert(data);
        _script = null;
        foreach (var added in _strings) data.Strings.Remove(added);
        foreach (var added in _variables) data.Variables.Remove(added);
        (_strings, _variables) = ([], []);
        _clone?.Undo();
        _clone = null;
    }
}

/// <summary>
/// Builds the one undoable edit that copies a resource under a new name: the library clone, then new texture page items with a copy of the pixels for a sprite, font or
/// tile set, so editing the copy never changes the original. The other links of the copy (sprite, parent, texture group) point at the same assets as the original.
/// </summary>
public static class ResourceDuplicate
{
    /// <summary>Every type that can be duplicated.</summary>
    public static readonly string[] All = ["objects", "scripts", "sprites", "tileSets", "sounds", "paths", "shaders", "fonts", "timelines", "rooms", "sequences", "animationCurves", "particleSystems"];

    /// <summary>Refuses a taken name.</summary>
    public static void CheckCopyFree(GameMakerData data, string type, string copy)
    {
        if (CopyPlanner.NameTaken(data, type, copy)) throw new InvalidOperationException($"A resource or code entry named '{copy}' exists already. Pick another name.");
    }

    /// <summary>Refuses a name that cannot be a file name, and an unusual one unless <paramref name="force"/>: the same rule as a new resource.</summary>
    public static void CheckCopyName(string copy, bool force = false) => ResourceListCommand.CheckPlainName(copy, force);

    public static EditCommand Build(string type, string source, string copy)
    {
        if (!All.Contains(type)) throw new InvalidOperationException($"A {type} entry cannot be duplicated.");
        return type is "sprites" or "fonts" or "tileSets" ? new GroupCommand([new CloneResourceCommand(type, source, copy), new UnsharePicturesCommand(type, copy)]) : new CloneResourceCommand(type, source, copy);
    }
}
