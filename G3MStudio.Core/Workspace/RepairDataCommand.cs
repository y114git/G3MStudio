using G3MLib.Analyzer.Decompiler;
using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MLib.Modding.Integrity;

namespace G3MStudio.Core.Workspace;

/// <summary>Thrown by <see cref="RepairDataCommand.Apply"/> when there is nothing to change, so no empty step lands in the history.</summary>
public sealed class NothingToRepairException : InvalidOperationException;

/// <summary>
/// Repairs broken links of the whole data file with G3MLib's integrity service, adds the missing code locals and sets the variable counters, as one edit.
/// The repair changes fields of many items, so before it runs the command keeps what it can touch; undo puts all of it back.
/// </summary>
public sealed class RepairDataCommand : EditCommand
{
    public const string Name = "repairData";

    private Snapshot? _snapshot;
    private readonly List<EditCodeCommand> _compiled = [];

    public override string Kind => Name;

    public override string Editor => "data";

    public override IReadOnlyDictionary<string, string> Args { get; } = new Dictionary<string, string>();

    public override long RetainedBytes => (_snapshot?.Bytes ?? 0) + _compiled.Sum(c => c.RetainedBytes);

    /// <summary>The code the last run compiled again, in order: a script it made global has a new entry name.</summary>
    public IReadOnlyList<EditCodeCommand> Compiled => _compiled;

    /// <summary>What the last run changed, one line per kind of repair.</summary>
    public IReadOnlyList<string> Repairs { get; private set; } = [];

    /// <summary>The errors of the integrity check that are still there after the last run, because no repair rule covers them.</summary>
    public IReadOnlyList<IntegrityIssue> Remaining { get; private set; } = [];

    public static RepairDataCommand FromArgs(IReadOnlyDictionary<string, string> _) => new();

    public override void Apply(GameMakerData data)
    {
        var snapshot = new Snapshot(data);
        var repairs = new List<string>();
        _compiled.Clear();
        try
        {
            var result = DataIntegrityService.RepairAndValidate(data);
            repairs.AddRange(result.Repairs);
            MakeScriptsGlobal(data);
            if (_compiled.Count > 0) repairs.Add($"made {_compiled.Count} scripts that declare functions global scripts");
            var scripts = _compiled.Count;
            EditCodeCommand.RecompileCallers(data, ScriptCalls.EarlyCallers(data), _compiled);
            if (_compiled.Count > scripts) repairs.Add($"compiled {_compiled.Count - scripts} code entries again that call a function made after them");
            var calls = ScriptCalls.Relink(data).Count;
            if (calls > 0) repairs.Add($"pointed {calls} calls at the function of a global script instead of the script itself");
            var functions = data.Functions?.Count ?? 0;
            ScriptCalls.DropUnused(data, [.. data.Functions ?? []]);
            if (data.Functions?.Count < functions) repairs.Add($"removed {functions - data.Functions.Count} functions from the function list that no longer exist and nothing calls");
            var locals = DataRepair.RestoreMissingCodeLocals(data);
            if (locals > 0) repairs.Add($"added code locals to {locals} code entries");
            var counters = (data.VarCount1, data.VarCount2, data.MaxLocalVarCount);
            DataRepair.ApplyVariableCounters(data);
            if (counters != (data.VarCount1, data.VarCount2, data.MaxLocalVarCount)) repairs.Add("set the variable counters");
            Remaining = [.. result.Issues.Where(i => i.Severity == IntegritySeverity.Error)];
        }
        catch
        {
            Undo(data, snapshot);
            throw;
        }

        if (repairs.Count == 0) throw new NothingToRepairException();
        (_snapshot, Repairs) = (snapshot, repairs);
    }

    // A plain script that declares functions: nothing can call them there, and a call of the script itself returns 0.
    private void MakeScriptsGlobal(GameMakerData data)
    {
        if (!ScriptCalls.HasFunctions(data)) return;
        foreach (var entry in (data.Scripts ?? []).Select(s => s?.Code).OfType<GameMakerCode>().Where(c => c.ParentEntry is null && c.ChildEntries.Count > 0 && c.Name?.Content?.StartsWith("gml_Script_", StringComparison.Ordinal) == true).Select(c => c.Name.Content).OfType<string>().ToList())
        {
            try
            {
                var edit = new EditCodeCommand(entry, CodeText.Decompile(data, entry));
                edit.Apply(data);
                if (edit.GlobalEntry is null)
                {
                    edit.Revert(data);
                    continue;
                }

                edit.KeepMacros(data);
                _compiled.Add(edit);
            }
            catch (Exception e) when (e is InvalidOperationException or DecompilerException or ArgumentException or NullReferenceException or IndexOutOfRangeException)
            {
                // A script that cannot be read or compiled stays as it is.
            }
        }
    }

    public override void Revert(GameMakerData data) => Undo(data, _snapshot);

    private void Undo(GameMakerData data, Snapshot? snapshot)
    {
        for (var i = _compiled.Count - 1; i >= 0; i--) _compiled[i].Revert(data);
        snapshot?.Restore();
    }

    /// <summary>The links the repair can change, and the lists and counters of <see cref="ModelSnapshot"/>.</summary>
    private sealed class Snapshot
    {
        private readonly ModelSnapshot _lists;
        private readonly List<(GameMakerCode Code, GameMakerCode? Parent, GameMakerCode[] Children)> _codes = [];
        private readonly List<(GameMakerInstruction Instruction, GameMakerFunction Function)> _calls = [];
        private readonly List<Action> _others = []; // the few links that are not in code: scripts, rooms, sounds, the branch

        public Snapshot(GameMakerData data)
        {
            _lists = new ModelSnapshot(data);
            foreach (var code in data.Code ?? [])
            {
                if (code is null) continue;
                _codes.Add((code, code.ParentEntry, [.. code.ChildEntries ?? []]));
                foreach (var instruction in code.Instructions)
                    if (instruction.ValueFunction is { } function) _calls.Add((instruction, function));
            }

            foreach (var script in data.Scripts ?? [])
                if (script is not null) Keep(script.Code, script, static (s, v) => s.Code = v);
            foreach (var room in data.Rooms ?? [])
            {
                if (room is null) continue;
                Keep(room.CreationCodeId, room, static (r, v) => r.CreationCodeId = v);
                foreach (var instance in room.GameObjects ?? [])
                    KeepInstance(instance);
                foreach (var layer in room.Layers ?? [])
                    foreach (var instance in layer?.InstancesData?.Instances ?? [])
                        KeepInstance(instance);
            }

            foreach (var sound in data.Sounds ?? [])
            {
                if (sound is null) continue;
                var (file, type) = (sound.AudioFile, sound.Type);
                _others.Add(() => (sound.AudioFile, sound.Type) = (file, type));
            }

            if (data.GeneralInfo is { } info)
            {
                var branch = info.Branch;
                _others.Add(() => info.Branch = branch);
            }
        }

        public long Bytes => 24L * _codes.Count + 16L * _calls.Count + 64L * _others.Count;

        private void KeepInstance(GameMakerRoom.GameObject? instance)
        {
            if (instance is null) return;
            Keep(instance.CreationCode, instance, static (i, v) => i.CreationCode = v);
            Keep(instance.PreCreateCode, instance, static (i, v) => i.PreCreateCode = v);
        }

        private void Keep<T>(GameMakerCode? code, T owner, Action<T, GameMakerCode?> set) => _others.Add(() => set(owner, code));

        public void Restore()
        {
            _lists.Restore();
            foreach (var (code, parent, children) in _codes)
            {
                code.ParentEntry = parent;
                code.ChildEntries.Clear();
                code.ChildEntries.AddRange(children);
            }

            foreach (var (instruction, function) in _calls) instruction.ValueFunction = function;
            foreach (var restore in _others) restore();
        }
    }
}
