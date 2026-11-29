using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.References;

namespace G3MStudio.Core.Workspace;

/// <summary>
/// Points the code string literals that equal a resource name at an entry of their own, so a rename of the name entry leaves them alone.
/// Reattach puts them back (undo, or a rename that failed).
/// </summary>
internal sealed class LiteralDetacher
{
    private readonly List<(GameMakerInstruction Instruction, GameMakerResourceById<GameMakerString, GameMakerChunkSTRG> Before)> _detached = [];
    private readonly List<GameMakerString> _added = [];

    /// <summary>
    /// True once a literal was moved, so the cached reference index is wrong after the edit and after its undo. It stays true after Reattach,
    /// because the history asks after the undo, when the literals are already back.
    /// </summary>
    public bool Moved { get; private set; }

    public void Detach(GameMakerData data, GameMakerNamedResource resource, string oldName, ReferenceIndex index) => Detach(data, resource.Name, oldName, index);

    /// <summary>The same for the literals that share the name entry <paramref name="name"/> (of a variable or a function).</summary>
    public void Detach(GameMakerData data, GameMakerString name, string oldName, ReferenceIndex index)
    {
        var literals = index.FindUsages(name).Where(u => u.InstructionOffset >= 0 && u.Holder is GameMakerInstruction { ValueString: not null }).Select(u => (GameMakerInstruction)u.Holder).Distinct().ToList();
        if (literals.Count == 0) return;
        var own = data.Strings.MakeString(oldName, true);
        _added.Add(own);
        Moved = true;
        foreach (var instruction in literals)
        {
            _detached.Add((instruction, instruction.ValueString));
            instruction.ValueString = new(own);
        }
    }

    public void Reattach(GameMakerData data)
    {
        for (var i = _detached.Count - 1; i >= 0; i--) _detached[i].Instruction.ValueString = _detached[i].Before; // the first record of an instruction holds its original
        foreach (var own in _added) data.Strings.Remove(own);
        _detached.Clear();
        _added.Clear();
    }
}
