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

    /// <summary>True when no literal was moved, so the cached reference index is still right.</summary>
    public bool IsEmpty => _detached.Count == 0;

    public void Detach(GameMakerData data, GameMakerNamedResource resource, string oldName, ReferenceIndex index)
    {
        var literals = index.FindUsages(resource.Name).Where(u => u.InstructionOffset >= 0 && u.Holder is GameMakerInstruction { ValueString: not null }).Select(u => (GameMakerInstruction)u.Holder).Distinct().ToList();
        if (literals.Count == 0) return;
        var own = data.Strings.MakeString(oldName, true);
        _added.Add(own);
        foreach (var instruction in literals)
        {
            _detached.Add((instruction, instruction.ValueString));
            instruction.ValueString = new(own);
        }
    }

    public void Reattach(GameMakerData data)
    {
        foreach (var (instruction, before) in _detached) instruction.ValueString = before;
        foreach (var own in _added) data.Strings.Remove(own);
        _detached.Clear();
        _added.Clear();
    }
}
