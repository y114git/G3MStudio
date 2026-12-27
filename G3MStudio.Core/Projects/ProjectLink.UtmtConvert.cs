using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.Project;
using G3MStudio.Core.ModPack;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Core.Projects;

/// <summary>Full and Delta projects that go on as a UTMT project.</summary>
public sealed partial class ProjectLink
{
    /// <summary>Goes on as a new UTMT project in <paramref name="folder"/> and opens the data file with it; see <see cref="ProjectService.ConvertToUtmtAsync"/>. Edits made meanwhile are made in the opened file.</summary>
    public async Task<Workspace.Workspace> ConvertToUtmtAsync(WorkspaceService service, string folder, string? original, SavePipeline pipeline, CancellationToken cancellationToken = default)
    {
        _workspace.Freeze();
        try
        {
            await SyncFirstAsync(pipeline, cancellationToken);
            IsBusy = true; // a save from here on would put the old project back in charge of the data file, also when that does not open again
            try
            {
                await service.Projects.ConvertToUtmtAsync(this, folder, original, pipeline, cancellationToken);
            }
            catch
            {
                IsBusy = false;
                throw;
            }

            var next = await service.OpenAsync(_workspace.Path, cancellationToken: CancellationToken.None);
            next.TakeQueued(_workspace);
            return next;
        }
        catch
        {
            if (service.Current == _workspace) _workspace.TakeQueued(_workspace);
            throw;
        }
    }

    /// <summary>
    /// The state of a new UTMT project made from this one. <paramref name="original"/> may be a copy without the audio beside the game: a sound that looks the same there then counts as unchanged,
    /// as in a Delta project, unless the Delta project has it.
    /// </summary>
    internal async Task StartConvertedAsync(ProjectRecord record, UtmtFolder folder, GameMakerData original, UtmtAsset[] outside)
    {
        var (assets, mine) = (UtmtAssets(original), UtmtAssets(_workspace.Data));
        HashSet<string> changed = IsDelta ? [.. (await G3MProjectService.OpenAsync(ProjectFile)).Resources.Where(r => r.Type == "Sounds").Select(r => r.Name)] : [];
        using var now = new Fingerprinter(_workspace.Data, _workspace.Path, record.Original.Path);
        using var then = new Fingerprinter(original);
        bool Same(Revision r) => r is { Unread: true, Asset.TypeKey: "sounds" } && !changed.Contains(r.Asset.Name) && mine.ContainsKey(r.Asset) && now.Shape("sounds", r.Asset.Name) == then.Shape("sounds", r.Asset.Name);
        var published = Revisions(original, record.Original.Path, record.Original.Path, assets, _ => null).Select(r => Same(r) ? Take(now, r.Asset, "sounds") : r).ToArray();
        StartUtmt(_userData, record, folder, [.. assets.Keys], published, outside);
    }

    private static readonly string[] GroupedKinds = ["sprites", "fonts", "tilesets"];

    /// <summary>What differs from the original outside the assets, which a UTMT project cannot hold: settings, orders, the groups, tags, UI layers, timelines, extensions, layer effects and the lists of start and end scripts. New rooms at the end of the order are no difference, a build adds them there too.</summary>
    internal UtmtAsset[] ChangedOutsideAssets(GameMakerData original)
    {
        var data = _workspace.Data;
        bool Settings(string name) => DataDiff.Properties(original, data, "general", name).Any(p => !p.Path.StartsWith("LastObj", StringComparison.Ordinal) && !p.Path.StartsWith("LastTile", StringComparison.Ordinal) && !p.Path.StartsWith("RoomOrder", StringComparison.Ordinal));
        static List<string> Order(GameMakerData d) => [.. d.GeneralInfo?.RoomOrder?.Select(r => r?.Resource?.Name?.Content ?? "") ?? []];
        static IEnumerable<string> Names(System.Collections.IEnumerable? items) => items?.Cast<object?>().OfType<object>().Select(ResourceTypes.NameOf) ?? [];
        // A new or renamed member of a texture group is no difference: only one that both files have can have moved.
        static string Members(GameMakerTextureGroupInfo group, GameMakerData other) => string.Join('\n', GroupedKinds.SelectMany(kind =>
            (TextureGroupMoveCommand.Members(group, kind)?.Cast<object?>().Select(TextureGroupMoveCommand.NameOf) ?? []).Intersect(Names(kind switch { "sprites" => other.Sprites, "fonts" => other.Fonts, _ => other.Backgrounds })).Order(StringComparer.Ordinal)));
        static IEnumerable<string> Groups(GameMakerData d, GameMakerData other) =>
        [
            .. d.AudioGroups?.Where(g => g is not null).Select(g => ResourceTypes.NameOf(g) + "|" + g.Path?.Content) ?? [], "",
            .. d.TextureGroupInfo?.Where(g => g is not null).Select(g => string.Join('|', ResourceTypes.NameOf(g), g.Directory?.Content, g.Extension?.Content, g.LoadType, Members(g, other))) ?? [],
        ];
        bool Listed(string type, System.Collections.IEnumerable? items, System.Collections.IEnumerable? old) => !Names(items).SequenceEqual(Names(old)) || Names(items).Any(name => DataDiff.Properties(original, data, type, name).Count > 0);
        // A build puts a new asset at the end of its list.
        bool Moved(Workspace.ResourceType type)
        {
            var both = Names(type.Items(original)).Intersect(Names(type.Items(data))).ToList();
            return !Names(type.Items(data)).Distinct().Take(both.Count).SequenceEqual(both);
        }

        static IEnumerable<string> Run(IEnumerable<GameMakerGlobalInit>? scripts) => scripts?.Select(EntryScriptsCommand.Describe) ?? [];
        // A build lists new global scripts as start scripts by itself, but no end scripts.
        static IEnumerable<string> Starts(GameMakerData d, GameMakerData other) => Run(d.GlobalInitScripts).Except(Run(d.GlobalInitScripts).Where(n => n.StartsWith("gml_GlobalScript_", StringComparison.Ordinal)).Except(Names(other.Code)));
        using var now = new Fingerprinter(data);
        using var then = new Fingerprinter(original);
        IEnumerable<UtmtAsset> Changed(string type, string key, System.Collections.IEnumerable? items, System.Collections.IEnumerable? old) =>
            Names(items).Union(Names(old)).Where(name => now.Of(key, name) != then.Of(key, name)).Select(name => new UtmtAsset(type, name));
        var (order, before) = (Order(data), Order(original));
        List<UtmtAsset> changed = [];
        if (Settings(ResourceTypes.GeneralInfoName) || !order.Take(before.Count).SequenceEqual(before) || order.Skip(before.Count).Intersect(Names(original.Rooms)).Any() || !(data.GeneralInfo?.GMS2GameGUID ?? []).SequenceEqual(original.GeneralInfo?.GMS2GameGUID ?? [])) changed.Add(new("GeneralInfo", ""));
        if (Settings(ResourceTypes.GameOptionsName)) changed.Add(new("Options", ""));
        if (!Groups(data, original).SequenceEqual(Groups(original, data))) changed.Add(new("Groups", ""));
        if (Settings(ResourceTypes.TagsName) || Settings(ResourceTypes.FeatureFlagsName) || Settings(ResourceTypes.LanguageName)
            || Listed("uiLayers", data.FORM.UILR?.List, original.FORM.UILR?.List) || Listed("filterEffects", data.FilterEffects, original.FilterEffects)
            || ResourceTypes.All.Any(t => t is { IsData: false, Key: not "general" } && Moved(t))
            || !Starts(data, original).SequenceEqual(Starts(original, data)) || !Run(data.GameEndScripts).SequenceEqual(Run(original.GameEndScripts))
            || UtmtRooms.EffectsDiffer(data, original)) changed.Add(new("Data", ""));
        return [.. changed, .. Changed("Timelines", "timelines", data.Timelines, original.Timelines), .. Changed("Extensions", "extensions", data.Extensions, original.Extensions)];
    }
}
