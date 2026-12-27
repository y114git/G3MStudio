using G3MLib.DataFile;
using G3MLib.DataFile.Models;

namespace G3MStudio.Core.Projects;

/// <summary>
/// The parts of a room a UTMT project has no place for: the effect of a layer that is no effect layer, whether an effect is on, and the instance ids that code can name. Importing a room removes the effects
/// and numbers all instances anew, so both are taken from the room as it was in the game's own data file.
/// </summary>
internal static class UtmtRooms
{
    internal sealed record Kept(GameMakerRoom Room, GameMakerRoom.Layer[] Layers, GameMakerRoom.GameObject[] Instances);

    public static Kept[] Keep(GameMakerData data) => [.. data.Rooms.Where(r => r is not null).Select(r => new Kept(r, [.. r.Layers ?? []], [.. r.GameObjects ?? []]))];

    public static void Restore(GameMakerData data, Kept[] before)
    {
        var known = before.ToDictionary(k => k.Room);
        foreach (var room in data.Rooms.Where(r => r is not null))
        {
            var old = known.TryGetValue(room, out var kept) ? kept : new Kept(room, [], []);
            foreach (var layer in (room.Layers ?? []).Except(old.Layers).Where(l => l is { EffectEnabled: false, EffectType: null })) // otherwise a script of the project set it
            {
                var was = old.Layers.FirstOrDefault(l => l.LayerId == layer.LayerId);
                layer.EffectEnabled = was?.EffectEnabled ?? true; // GameMaker writes it as on
                if (layer.EffectData is { } effect) (layer.EffectType, layer.EffectProperties) = (effect.EffectType, effect.Properties); // the import fills only the place older versions read
                else if (was is { EffectType: not null, EffectData: null }) (layer.EffectType, layer.EffectProperties) = (was.EffectType, was.EffectProperties);
            }

            RestoreIds(room, old.Instances);
        }
    }

    /// <summary>True when a room has an effect that <see cref="Restore"/> does not bring back from <paramref name="original"/>.</summary>
    public static bool EffectsDiffer(GameMakerData data, GameMakerData original)
    {
        static string? Effect(GameMakerRoom.Layer? layer) => layer?.EffectType?.Content is not { } type ? null
            : layer.EffectData is not null ? layer.EffectEnabled.ToString() : type + layer.EffectEnabled + string.Join('|', layer.EffectProperties?.Select(p => p.Name?.Content + "=" + p.Value?.Content) ?? []);
        return data.Rooms.Where(r => r is not null).Any(room =>
        {
            var old = original.Rooms.FirstOrDefault(r => r?.Name?.Content == room.Name?.Content)?.Layers;
            return (room.Layers ?? []).Any(l => old?.FirstOrDefault(o => o.LayerId == l.LayerId) is { } was ? Effect(l) != Effect(was) : Effect(l) is { } effect && effect != bool.TrueString);
        });
    }

    private static void RestoreIds(GameMakerRoom room, GameMakerRoom.GameObject[] old)
    {
        var fresh = (room.GameObjects ?? []).Except(old).ToList();
        var left = old.Except(room.GameObjects ?? []).ToList();
        Dictionary<uint, uint> ids = [];
        void Match(GameMakerRoom.GameObject now, GameMakerRoom.GameObject then)
        {
            ids[now.InstanceID] = then.InstanceID;
            now.InstanceID = then.InstanceID;
            left.Remove(then);
            fresh.Remove(now);
        }

        void MatchBy(Func<GameMakerRoom.GameObject, GameMakerRoom.GameObject, bool> same)
        {
            foreach (var now in fresh.ToList())
                if (left.Find(o => o.ObjectDefinition == now.ObjectDefinition && same(o, now)) is { } then) Match(now, then);
        }

        // Its own creation code tells an instance best, then its place.
        MatchBy((a, b) => a.CreationCode == b.CreationCode && a.X == b.X && a.Y == b.Y);
        MatchBy((a, b) => a.CreationCode is not null && a.CreationCode == b.CreationCode);
        MatchBy((a, b) => a.X == b.X && a.Y == b.Y);
        // Moved ones are only told apart by their order, which says nothing once one of them was added or removed.
        foreach (var group in fresh.GroupBy(i => i.ObjectDefinition).ToList())
        {
            var then = left.Where(o => o.ObjectDefinition == group.Key).ToList();
            if (then.Count != group.Count()) continue;
            foreach (var (now, was) in group.Zip(then).ToList()) Match(now, was);
        }

        if (room.InstanceCreationOrderIDs?.InstanceIDs is not { } order) return;
        for (var i = 0; i < order.Count; i++) order[i] = ids.GetValueOrDefault(order[i], order[i]);
    }
}
