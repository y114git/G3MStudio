using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.References;

namespace G3MStudio.Core.Workspace;

/// <param name="OwnerType">Explorer type key of the entry that holds the reference, or null for a section of the file.</param>
/// <param name="OwnerName">Name of that entry.</param>
/// <param name="Where">How it is held: a property, or the kind of use in code with its instruction offset.</param>
public sealed record UsageHit(string? OwnerType, string OwnerName, string Where);

/// <summary>Find usages of a resource (design/shell.md, Edit menu): every place that holds a reference to it, from the reverse reference index of the library.</summary>
public static class UsageSearch
{
    public static async Task<IReadOnlyList<UsageHit>> FindAsync(Workspace workspace, string type, string name, CancellationToken cancellationToken = default)
    {
        return await Task.Run(() =>
        {
            workspace.PrepareReferences(cancellationToken);
            using (workspace.Lock.Read())
            {
                var target = ResourceTypes.Find(workspace.Data, ResourceTypes.KeyOf(type, name)) ?? throw new InvalidOperationException($"'{name}' was not found in {type}.");
                var index = ReferenceCache.Of(workspace.Data).Get(workspace.Data, cancellationToken);
                // The uses of one code entry come in the order of their instruction offsets (numerically), so the n-th hit of an entry is its n-th use in the text.
                return (IReadOnlyList<UsageHit>)[.. index.FindUsages(target)
                    .Select(r => (Hit: new UsageHit(TypeKeyOf(r.Owner), OwnerNameOf(r), r.InstructionOffset >= 0 ? $"{r.Member} @{r.InstructionOffset}" : r.Member), r.InstructionOffset))
                    .OrderBy(h => h.Hit.OwnerType, StringComparer.Ordinal).ThenBy(h => h.Hit.OwnerName, StringComparer.Ordinal).ThenBy(h => h.InstructionOffset).ThenBy(h => h.Hit.Where, StringComparer.Ordinal)
                    .Select(h => h.Hit)];
            }
        }, cancellationToken);
    }

    /// <summary>The name a resource has in decompiled code: a function of a global script is the resource "gml_Script_name" and is written "name".</summary>
    public static string CodeNameOf(string name) => name.StartsWith("gml_Script_", StringComparison.Ordinal) ? name["gml_Script_".Length..] : name;

    /// <summary>
    /// Start of the <paramref name="skip"/>-th (zero based) whole-identifier match of <paramref name="name"/> in <paramref name="text"/>, searching from <paramref name="from"/> up to
    /// <paramref name="to"/> (the end when negative); the first match when there are fewer, -1 when there is none. A hit of compiled code has an instruction offset but no line, so the text decides.
    /// </summary>
    public static int FindUse(string text, string name, int skip, int from = 0, int to = -1)
    {
        if (name.Length == 0) return -1;
        if (to < 0) to = text.Length;
        var starts = new List<int>();
        for (var at = text.IndexOf(name, from, to - from, StringComparison.Ordinal); at >= 0 && starts.Count <= skip; at = at + name.Length >= to ? -1 : text.IndexOf(name, at + name.Length, to - at - name.Length, StringComparison.Ordinal))
        {
            var before = at > 0 && (char.IsLetterOrDigit(text[at - 1]) || text[at - 1] == '_');
            var after = at + name.Length < text.Length && (char.IsLetterOrDigit(text[at + name.Length]) || text[at + name.Length] == '_');
            if (!before && !after) starts.Add(at);
        }

        return starts.Count == 0 ? -1 : starts[starts.Count > skip ? skip : 0];
    }

    /// <summary>"12: text of the line" for the use that <see cref="FindUse"/> finds, or null when the name is not in the text.</summary>
    public static string? Describe(string text, string name, int skip)
    {
        var at = FindUse(text, name, skip);
        if (at < 0) return null;
        var start = text.LastIndexOf('\n', at) + 1;
        var end = text.IndexOf('\n', at) is var e and >= 0 ? e : text.Length;
        var line = text.AsSpan(start, end - start).Trim().ToString();
        return $"{1 + text.AsSpan(0, at).Count('\n')}: {(line.Length > 100 ? line[..100] + "..." : line)}";
    }

    /// <summary>The types Find Unreferenced Assets looks through: the assets a game makes, not the sections of the file.</summary>
    public static readonly string[] AssetTypes = ["sprites", "tileSets", "sounds", "paths", "scripts", "shaders", "fonts", "timelines", "objects", "rooms", "sequences", "animationCurves", "particleSystems"];

    /// <summary>
    /// Every asset of the types that nothing live refers to, whole chains included: an asset used only by assets found unused is found too, and a use by the asset itself does not count.
    /// One source for Find Unreferenced Assets and the unused resources window. A <paramref name="keep"/> asset may still be used in a way the index cannot see (the window keeps
    /// those): it is listed, but what it uses stays live.
    /// </summary>
    public static IReadOnlyList<(string Type, object Item)> UnreferencedAssets(GameMakerData data, ReferenceIndex index, Func<string, object, bool>? keep = null, CancellationToken cancellationToken = default)
    {
        var direct = new HashSet<object>(index.FindUnreferenced(UnreferencedKind.Assets), ReferenceEqualityComparer.Instance);
        var dead = new HashSet<object>(ReferenceEqualityComparer.Instance); // gone, so what it uses loses that user
        var listed = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var all = ResourceTypes.All.Where(t => AssetTypes.Contains(t.Key)).SelectMany(t => (t.Items(data) ?? []).Select(item => (Type: t.Key, Item: item))).ToList();
        // The library counts the code of a dead resource as a live user, because the code entry owns its references, not the object or room that holds it.
        // Repeat with that code counted as part of its holder until nothing more turns up.
        var holders = new Dictionary<object, object[]>(ReferenceEqualityComparer.Instance);
        bool Gone(object owner, object candidate) => ReferenceEquals(owner, candidate) || dead.Contains(owner)
            || owner is GameMakerCode code && HoldersOf(index, holders, code) is { Length: > 0 } held && held.All(h => ReferenceEquals(h, candidate) || dead.Contains(h)); // code a live entry also holds runs
        bool grew;
        do
        {
            grew = false;
            foreach (var (type, item) in all)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (listed.Contains(item) || !direct.Contains(item) && !index.FindUsages(item).All(r => Gone(r.Owner, item))) continue;
                listed.Add(item);
                if (keep?.Invoke(type, item) != true) dead.Add(item);
                grew = true;
            }
        }
        while (grew);

        return [.. all.Where(a => listed.Contains(a.Item))];
    }

    // The entries that hold the code entry (an object's event, a room's creation code); a child entry is held through its parent.
    private static object[] HoldersOf(ReferenceIndex index, Dictionary<object, object[]> cache, GameMakerCode code)
    {
        if (cache.TryGetValue(code, out var known)) return known;
        var found = index.FindUsages(code).Select(r => r.Owner);
        if (code.ParentEntry is { } parent) found = found.Concat(index.FindUsages(parent).Select(r => r.Owner));
        return cache[code] = [.. found.Where(o => o is not GameMakerCode)];
    }

    /// <summary>Every asset of the types that no live entry of the file refers to (UTMT-SRCH-04), from one reverse reference index. A room or an object the game starts with by position still counts as unreferenced.</summary>
    public static async Task<IReadOnlyList<UsageHit>> FindUnreferencedAsync(Workspace workspace, CancellationToken cancellationToken = default)
    {
        return await Task.Run(() =>
        {
            workspace.PrepareReferences(cancellationToken);
            using (workspace.Lock.Read())
            {
                var index = ReferenceCache.Of(workspace.Data).Get(workspace.Data, cancellationToken);
                return (IReadOnlyList<UsageHit>)[.. UnreferencedAssets(workspace.Data, index, cancellationToken: cancellationToken).Select(d => new UsageHit(d.Type, ResourceTypes.NameOf(d.Item), string.Empty))];
            }
        }, cancellationToken);
    }

    /// <summary>True when the owner of a reference is the resource itself or one of its code entries (an object's event code, a script's code, a room's creation code).</summary>
    public static bool OwnedBy(object owner, object resource, string type, string name)
    {
        if (ReferenceEquals(owner, resource)) return true;
        if (owner is not GameMakerCode code) return false;
        var entry = (code.ParentEntry ?? code).Name?.Content ?? "";
        return type switch
        {
            "objects" => entry.StartsWith($"gml_Object_{name}_", StringComparison.Ordinal),
            "scripts" => entry == "gml_Script_" + name || entry == "gml_GlobalScript_" + name,
            "rooms" => entry.StartsWith($"gml_Room_{name}_", StringComparison.Ordinal) || entry.StartsWith($"gml_RoomCC_{name}_", StringComparison.Ordinal),
            "timelines" => entry.StartsWith($"gml_Timeline_{name}_", StringComparison.Ordinal),
            _ => false,
        };
    }

    /// <summary>What the resource uses: the assets that its own properties and its code refer to, one hit per asset (OwnerType and OwnerName name the asset, so a double click opens it; Where is the first way it is used).</summary>
    public static async Task<IReadOnlyList<UsageHit>> FindUsesAsync(Workspace workspace, string type, string name, CancellationToken cancellationToken = default)
    {
        return await Task.Run(() =>
        {
            workspace.PrepareReferences(cancellationToken);
            using (workspace.Lock.Read())
            {
                var resource = ResourceTypes.Find(workspace.Data, ResourceTypes.KeyOf(type, name)) ?? throw new InvalidOperationException($"'{name}' was not found in {type}.");
                var index = ReferenceCache.Of(workspace.Data).Get(workspace.Data, cancellationToken);
                var found = new List<UsageHit>();
                foreach (var other in ResourceTypes.All.Where(t => AssetTypes.Contains(t.Key)))
                {
                    foreach (var item in other.Items(workspace.Data) ?? [])
                    {
                        if (ReferenceEquals(item, resource) || ResourceTypes.NameOf(item) is not { } itemName) continue;
                        var use = index.FindUsages(item).FirstOrDefault(r => OwnedBy(r.Owner, resource, type, name));
                        if (use.Owner is not null) found.Add(new UsageHit(other.Key, itemName, use.Member));
                    }
                }

                return (IReadOnlyList<UsageHit>)[.. found.OrderBy(h => h.OwnerType, StringComparer.Ordinal).ThenBy(h => h.OwnerName, StringComparer.Ordinal)];
            }
        }, cancellationToken);
    }

    /// <summary>The objects whose parent is the object <paramref name="name"/> (UTMT-SRCH-06).</summary>
    public static async Task<IReadOnlyList<UsageHit>> FindChildrenAsync(Workspace workspace, string name, CancellationToken cancellationToken = default)
    {
        return await Task.Run(() =>
        {
            using (workspace.Lock.Read())
                return (IReadOnlyList<UsageHit>)[.. workspace.Data.GameObjects.Where(o => o.ParentId?.Name?.Content == name).Select(o => new UsageHit("objects", ResourceTypes.NameOf(o), string.Empty))];
        }, cancellationToken);
    }

    /// <summary>The tile layers of rooms that place tile <paramref name="index"/> of the tile set <paramref name="set"/> (UTMT-SRCH-07); the low 19 bits of a tile cell are its index, the rest are flip and rotate flags.</summary>
    public static async Task<IReadOnlyList<UsageHit>> FindTileAsync(Workspace workspace, string set, int index, CancellationToken cancellationToken = default)
    {
        // Index 0 of a tile set is the empty tile, so no layer uses it.
        if (index <= 0) return [];
        return await Task.Run(() =>
        {
            using (workspace.Lock.Read())
            {
                if (ResourceTypes.Find(workspace.Data, ResourceTypes.KeyOf("tileSets", set)) is not GameMakerBackground background) return (IReadOnlyList<UsageHit>)[];
                // The library masks the flip and rotate flags off each cell; one hit per layer, not per cell.
                return [.. ReferenceIndex.FindTileUses(workspace.Data, background, index).Select(u => (u.Room, u.Layer)).Distinct()
                    .Select(u => new UsageHit("rooms", ResourceTypes.NameOf(u.Room), u.Layer?.LayerName?.Content ?? string.Empty))];
            }
        }, cancellationToken);
    }

    /// <summary>How many places hold a reference to the object itself (for a string table entry, its number of uses).</summary>
    public static async Task<int> CountAsync(Workspace workspace, object target, CancellationToken cancellationToken = default)
    {
        return await Task.Run(() =>
        {
            workspace.PrepareReferences(cancellationToken);
            using (workspace.Lock.Read()) return ReferenceCache.Of(workspace.Data).Get(workspace.Data, cancellationToken).FindUsages(target).Count;
        }, cancellationToken);
    }

    private static string OwnerNameOf(Reference reference) => reference.Owner switch
    {
        GameMakerGeneralInfo => ResourceTypes.GeneralInfoName,
        GameMakerOptions => ResourceTypes.GameOptionsName,
        GameMakerTags => ResourceTypes.TagsName,
        GameMakerFeatureFlags => ResourceTypes.FeatureFlagsName,
        GameMakerLanguage => ResourceTypes.LanguageName,
        _ => reference.OwnerName,
    };

    /// <summary>The Explorer type of an entry, so a usage can be opened.</summary>
    public static string? TypeKeyOf(object owner) => owner switch
    {
        GameMakerSprite => "sprites",
        GameMakerBackground => "tileSets",
        GameMakerSound => "sounds",
        GameMakerPath => "paths",
        GameMakerScript => "scripts",
        GameMakerShader => "shaders",
        GameMakerFont => "fonts",
        GameMakerTimeline => "timelines",
        GameMakerGameObject => "objects",
        GameMakerRoom => "rooms",
        GameMakerExtension => "extensions",
        GameMakerSequence => "sequences",
        GameMakerAnimationCurve => "animationCurves",
        GameMakerParticleSystem => "particleSystems",
        GameMakerCode => "code",
        GameMakerGeneralInfo or GameMakerOptions => "general",
        _ => null,
    };
}
