using G3MLib.DataFile;
using G3MLib.DataFile.Models;

namespace G3MStudio.Core.Workspace;

/// <summary>Finds what still points at a code entry, so removing an event takes away only code nothing else runs.</summary>
internal static class CodeHolders
{
    /// <summary>
    /// True when an event outside <paramref name="leaving"/>, a timeline moment, a script, a start or end script, or a room or instance creation code still points at the code,
    /// or at one of its child entries (a function declared in it), which live inside its bytecode.
    /// </summary>
    public static bool HeldOutside(GameMakerData data, GameMakerCode code, IReadOnlySet<GameMakerGameObject.Event> leaving) =>
        Held(data, code, leaving) || (code.ChildEntries ?? []).Any(child => child is not null && Held(data, child, leaving));

    private static bool Held(GameMakerData data, GameMakerCode code, IReadOnlySet<GameMakerGameObject.Event> leaving)
    {
        foreach (var owner in data.GameObjects ?? [])
            foreach (var events in owner?.Events ?? [])
                foreach (var e in events ?? [])
                    if (e is not null && !leaving.Contains(e) && e.Actions.Any(a => ReferenceEquals(a?.CodeId, code))) return true;
        foreach (var timeline in data.Timelines ?? [])
            foreach (var moment in timeline?.Moments ?? [])
                if ((moment?.Event ?? []).Any(a => ReferenceEquals(a?.CodeId, code))) return true;
        if ((data.Scripts ?? []).Any(s => ReferenceEquals(s?.Code, code))) return true;
        if (new[] { data.GlobalInitScripts, data.GameEndScripts }.Any(l => (l ?? []).Any(g => ReferenceEquals(g?.Code, code)))) return true;
        foreach (var room in data.Rooms ?? [])
        {
            if (room is null) continue;
            if (ReferenceEquals(room.CreationCodeId, code)) return true;
            var instances = (room.GameObjects ?? []).Concat((room.Layers ?? []).SelectMany(l => l?.InstancesData?.Instances ?? []));
            if (instances.Any(i => i is not null && (ReferenceEquals(i.CreationCode, code) || ReferenceEquals(i.PreCreateCode, code)))) return true;
        }

        return false;
    }
}
