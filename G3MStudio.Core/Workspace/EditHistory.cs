using G3MLib.DataFile;

namespace G3MStudio.Core.Workspace;

/// <summary>One undo stack per workspace (design/shell.md 14.4). <see cref="Recorded"/> feeds the journal.</summary>
public sealed partial class EditHistory(GameMakerData data)
{
    private readonly List<EditCommand> _items = [];
    private readonly List<long> _sizes = [];
    private long _bytes;
    private int _saved;

    /// <summary>The Studio side read only list; null (a bare history in tests) locks nothing. Undo and redo are not checked: they only reverse what was allowed.</summary>
    public ResourceLocks? Locks { get; set; }

    /// <summary>Applies the command; if it throws, nothing is recorded and the model is as before.</summary>
    public void Execute(EditCommand command)
    {
        ThrowIfFrozen();
        Locks?.Check(command);
        command.Apply(data);
        Commit(command);
    }

    /// <summary>Records a command that was applied already (by <see cref="Workspace.EditInBackground"/>, which applies off the calling thread).</summary>
    internal void Commit(EditCommand command)
    {
        command.ListedInstances = RoomFormat.ListFirstInstances(data);
        if (_saved > Position) _saved = -1;
        _items.RemoveRange(Position, _items.Count - Position);
        _bytes -= _sizes.Skip(Position).Sum();
        _sizes.RemoveRange(Position, _sizes.Count - Position);
        _items.Add(command);
        _sizes.Add(command.RetainedBytes);
        _bytes += _sizes[^1];
        Position++;
        Trim();
        Notify("do", command);
    }

    public void Undo() => Undo(false);

    internal void Undo(bool recoveredFiles)
    {
        ThrowIfFrozen();
        if (Position == 0) throw new InvalidOperationException("Nothing to undo.");
        var command = _items[Position - 1];
        if (command.ListedInstances is { } listed) listed.Room.InstanceCreationOrderIDs = listed.Before ?? new();
        if (!recoveredFiles || command is not IncludedBytesCommand) command.Revert(data);
        Position--;
        Notify("undo", command);
    }

    public void Redo() => Redo(false);

    internal void Redo(bool recoveredFiles)
    {
        ThrowIfFrozen();
        if (Position == _items.Count) throw new InvalidOperationException("Nothing to redo.");
        var command = _items[Position];
        if (!recoveredFiles || command is not IncludedBytesCommand) command.Apply(data);
        command.ListedInstances = RoomFormat.ListFirstInstances(data);
        Position++;
        Notify("redo", command);
    }
}
