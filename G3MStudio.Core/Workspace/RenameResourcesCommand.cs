using System.Text.Json;
using G3MLib.DataFile;
using G3MLib.DataFile.References;

namespace G3MStudio.Core.Workspace;

/// <summary>One rename of a <see cref="RenameResourcesCommand"/>: a resource type key, the old name and the new one.</summary>
public sealed record ResourceRename(string Type, string Old, string New);

/// <summary>
/// Renames several resources as one edit, through G3MLib's rename service, which judges name clashes on the names after the whole batch: names may swap or shift
/// (a to b and b to a). Renames whose code entries share a name string (a collision event of two renamed objects) run in a later round of the same edit.
/// </summary>
public sealed class RenameResourcesCommand(IReadOnlyList<ResourceRename> renames, bool renameStrings = true) : EditCommand
{
    public const string Name = "renameMany";

    private readonly List<RenameChangeSet> _rounds = [];
    private readonly LiteralDetacher _literals = new();
    private IReadOnlyList<ProjectTouch>? _touches;

    public override string Kind => Name;

    public override string Editor => "explorer";

    public IReadOnlyList<ResourceRename> Renames => renames;

    public override IReadOnlyDictionary<string, string> Args { get; } = new Dictionary<string, string> { ["items"] = JsonSerializer.Serialize(renames) }
        .Concat(renameStrings ? [] : [new KeyValuePair<string, string>("strings", "0")]).ToDictionary();

    public static RenameResourcesCommand FromArgs(IReadOnlyDictionary<string, string> args) => new(JsonSerializer.Deserialize<List<ResourceRename>>(args["items"]) ?? [], args.GetValueOrDefault("strings") != "0");

    public override IReadOnlyList<ProjectTouch>? Touches => _touches;

    public override bool KeepsReferences => _literals.IsEmpty;

    public override void Apply(GameMakerData data)
    {
        // The history drops the cached index after every edit but a rename, so it is never stale here.
        var index = ReferenceCache.Of(data).Get(data);
        var resources = renames.Select(r => Find(data, r)).ToList();
        _literals.Reattach(data);
        if (!renameStrings)
            foreach (var (resource, rename) in resources.Zip(renames)) _literals.Detach(data, resource, rename.Old, index);
        var left = resources.Select((resource, i) => RenameRequest.ForResource(resource, renames[i].New)).ToList();
        _rounds.Clear();
        try
        {
            // Two renames that change one name string (a collision event of two renamed objects) cannot share a round. When they also swap names,
            // the first of them would take a name that is still in use, so every resource goes through a unique temporary name first.
            if (RenameService.PlanRenames(data, left, index).Conflicts.Any(c => c.Reason == RenameFailure.Overlap))
            {
                RunRounds(data, [.. resources.Select(r => RenameRequest.ForResource(r, $"g3m_tmp_{Guid.NewGuid():N}"))], index);
            }

            RunRounds(data, left, index);
        }
        catch
        {
            Revert(data);
            throw;
        }

        _touches = RenameResourceCommand.ProjectTouches([.. _rounds.SelectMany(c => c)], resources.SelectMany(index.FindUsages), _rounds.SelectMany(c => c.Uses), index);
    }

    public override void Revert(GameMakerData data)
    {
        for (var i = _rounds.Count - 1; i >= 0; i--) _rounds[i].Undo();
        _rounds.Clear();
        _literals.Reattach(data);
    }

    private void RunRounds(GameMakerData data, List<RenameRequest> left, ReferenceIndex index)
    {
        while (left.Count > 0)
        {
            var plan = RenameService.PlanRenames(data, left, index);
            var overlapping = plan.Conflicts.Where(c => c.Reason == RenameFailure.Overlap).Select(c => c.Request).ToHashSet();
            if (overlapping.Count > 0)
            {
                plan = RenameService.PlanRenames(data, left.Where(r => !overlapping.Contains(r)), index);
                left = [.. left.Where(overlapping.Contains)];
            }
            else left = [];

            if (plan.Conflicts.Count > 0) throw new InvalidOperationException(plan.Conflicts[0].Message);
            _rounds.Add(RenameService.Apply(plan));
        }
    }

    private static GameMakerNamedResource Find(GameMakerData data, ResourceRename r) =>
        ResourceTypes.All.FirstOrDefault(t => t.Key == r.Type)?.Items(data)?.OfType<GameMakerNamedResource>().FirstOrDefault(x => ResourceTypes.NameOf(x) == r.Old)
        ?? throw new InvalidOperationException($"'{r.Old}' was not found in {r.Type}.");
}
