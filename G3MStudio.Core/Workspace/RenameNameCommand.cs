using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.References;

namespace G3MStudio.Core.Workspace;

/// <summary>
/// Renames a global or instance variable, or a function defined in game code, through G3MLib's rename service: the name entries change, so every code entry
/// that uses the name follows, whether or not it can be decompiled. A name used after a dot (other.hp, a struct key) changes with it.
/// A function is also a variable of the same name (the code calls it through that variable), so both are renamed.
/// </summary>
public sealed class RenameNameCommand(string what, string oldName, string newName) : EditCommand
{
    public const string Name = "renameName", Variable = "variable", Function = "function";

    private readonly List<RenameChangeSet> _changes = [];

    public override string Kind => Name;

    public override string Editor => "code";

    public override IReadOnlyDictionary<string, string> Args { get; } = new Dictionary<string, string> { ["what"] = what, ["old"] = oldName, ["new"] = newName };

    // Only the text of name strings changes, so the cached reverse index stays valid.
    public override bool KeepsReferences => true;

    /// <summary>The refusal of the rename service for this name, or null when it can run.</summary>
    public static string? Refusal(GameMakerData data, string what, string oldName, string newName)
    {
        var plan = RenameService.PlanRenames(data, Requests(data, what, oldName, newName));
        return plan.Conflicts.Count == 0 ? null : plan.Conflicts[0].Message;
    }

    /// <summary>The top-level code entries that use the variable or function, so a caller can tell which of them it could not read.</summary>
    public static IReadOnlyList<string> UsersOf(GameMakerData data, string what, string name)
    {
        var index = ReferenceCache.Of(data).Get(data);
        var uses = index.FindVariableUsages(name).Concat(what == Variable ? [] : index.FindFunctionUsages("gml_Script_" + name));
        return [.. uses.Select(u => u.Owner).OfType<GameMakerCode>().Select(c => (c.ParentEntry ?? c).Name?.Content).OfType<string>().Distinct()];
    }

    public override void Apply(GameMakerData data)
    {
        var plan = RenameService.PlanRenames(data, Requests(data, what, oldName, newName));
        if (plan.Conflicts.Count > 0) throw new RenameException(plan.Conflicts[0].Reason, plan.Conflicts[0].Message);
        _changes.Clear();
        _changes.Add(RenameService.Apply(plan));
    }

    public override void Revert(GameMakerData data)
    {
        foreach (var changes in Enumerable.Reverse(_changes)) changes.Undo();
        _changes.Clear();
    }

    private static List<RenameRequest> Requests(GameMakerData data, string what, string oldName, string newName)
    {
        if (what == Variable) return [RenameRequest.ForVariable(oldName, newName)];
        List<RenameRequest> requests = [RenameRequest.ForFunction(oldName, newName)];
        if (data.Variables.Any(v => v?.Name?.Content == oldName)) requests.Add(RenameRequest.ForVariable(oldName, newName));
        return requests;
    }
}
