using G3MLib.DataFile.References;
using G3MLib.DataFile;
using G3MLib.DataFile.Models;

namespace G3MStudio.Core.Workspace;

/// <summary>Edits on several resources chosen in the Explorer, each as one undoable group.</summary>
public static class BulkResources
{
    /// <summary>The entries of a selection as (type, name), in selection order, without repeats.</summary>
    public static IReadOnlyList<(string Type, string Name)> Split(IEnumerable<string> keys) =>
        [.. keys.Select(ResourceTypes.SplitKey).OfType<(string, string)>().Distinct()];

    /// <summary>
    /// One edit that deletes every item; an item that something uses first has those uses cleared, as a single delete does. Scripts go last, so the code of the other items no longer
    /// calls them, and a call from one leaving script to another does not hold either back.
    /// </summary>
    public static EditCommand Delete(IReadOnlyList<(string Type, string Name, bool Used)> items, bool keepCodeUses = false)
    {
        var scripts = items.Where(i => i.Type == "scripts").Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
        return new GroupCommand([.. items.OrderBy(i => i.Type == "scripts").SelectMany(i =>
        {
            var delete = new ResourceListCommand(i.Type, ResourceListCommand.Delete, i.Name, keepCodeUses) { LeavingScripts = scripts };
            return i.Used ? new EditCommand[] { new ClearReferencesCommand(i.Type, i.Name, keepCodeUses), delete } : [delete];
        })]);
    }

    /// <summary>The items without the function scripts (gml_Script_name) of the global scripts among them, which go when their script is deleted.</summary>
    public static IReadOnlyList<(string Type, string Name)> WithoutInner(GameMakerData data, IReadOnlyList<(string Type, string Name)> items)
    {
        var chosen = items.Where(i => i.Type == "scripts").Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
        var code = data.Scripts.Where(s => s?.Name?.Content is { } name && chosen.Contains(name)).Select(s => s.Code).OfType<GameMakerCode>().ToHashSet();
        var inner = data.Scripts.Where(s => s?.Code?.ParentEntry is { } parent && code.Contains(parent)).Select(s => s.Name.Content).ToHashSet(StringComparer.Ordinal);
        return [.. items.Where(i => i.Type != "scripts" || !inner.Contains(i.Name))];
    }

    /// <summary>A free name for a copy: name_copy, then name_copy2, name_copy3. <paramref name="taken"/> holds the copies chosen so far in the same batch.</summary>
    public static string CopyName(GameMakerData data, string name, ISet<string> taken)
    {
        var copy = name + "_copy";
        for (var n = 2; RenameService.IsNameInUse(data, copy) || taken.Contains(copy); n++) copy = $"{name}_copy{n}";
        taken.Add(copy);
        return copy;
    }

    /// <summary>One edit that copies every item that can be copied; returns the new keys. </summary>
    public static EditCommand Duplicate(GameMakerData data, IReadOnlyList<(string Type, string Name)> items, out IReadOnlyList<string> newKeys)
    {
        var taken = new HashSet<string>(StringComparer.Ordinal);
        var commands = new List<EditCommand>();
        var keys = new List<string>();
        foreach (var (type, name) in items.Where(i => ResourceDuplicate.All.Contains(i.Type)))
        {
            var copy = CopyName(data, name, taken);
            commands.Add(ResourceDuplicate.Build(type, name, copy));
            keys.Add(ResourceTypes.KeyOf(type, copy));
        }

        newKeys = keys;
        return new GroupCommand(commands);
    }
}
