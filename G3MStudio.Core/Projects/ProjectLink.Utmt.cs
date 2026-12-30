using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using G3MLib.DataFile;
using G3MLib.DataFile.Project;
using G3MStudio.Core.Localization;
using G3MStudio.Core.ModPack;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Core.Projects;

public sealed partial class ProjectLink
{
    // Unread: part of the content cannot be read, such as a sound whose audio group file is missing; the fingerprint is then of the rest. Fingerprint: "" when it was written without comparing (the next full comparison writes it again if needed).
    private sealed record Revision(UtmtAsset Asset, string? Fingerprint, string? Source, bool Unread = false);

    // Hashes: the project files as Studio last read or wrote them. Unsupported and Unmarked: edits that only the data file has.
    private sealed record UtmtState(Dictionary<string, string> Hashes, UtmtAsset[] Original, Revision[] Published, Revision[] Sources, UtmtAsset[] Unsupported, UtmtAsset[] Unmarked);

    private UtmtState? _utmt;

    private UtmtState Tracked => _utmt ?? throw new InvalidOperationException(Localizer.Current["utmtText.studioOnly"]);

    private static string StatePath(UserData userData, ProjectRecord record) => userData.Combine("projects", record.Id, "utmt.json");

    internal static bool HasUtmtState(UserData userData, ProjectRecord record) => File.Exists(StatePath(userData, record));

    internal static Dictionary<UtmtAsset, (string Key, IProjectAsset Item)> UtmtAssets(GameMakerData data)
    {
        Dictionary<UtmtAsset, (string, IProjectAsset)> assets = [];
        foreach (var type in ResourceTypes.All)
            foreach (var item in type.Items(data) ?? [])
                if (item is IProjectAsset { ProjectExportable: true } asset)
                    assets.TryAdd(new(asset.ProjectAssetType.ToString(), ResourceTypes.NameOf(item)), (type.Key, asset));
        return assets;
    }

    // The asset type of a touched project type, or null for one a UTMT project has no files for.
    private static string? AssetType(string touched)
    {
        var name = touched switch { "CodeEntries" => Code, "Tilesets" => "Background", _ => touched.TrimEnd('s') };
        return Enum.IsDefined(typeof(SerializableAssetType), name) ? name : null;
    }

    private const string Code = nameof(SerializableAssetType.Code);

    private static string CodeHash(GameMakerData data, string name) => UtmtFolder.Hash(Encoding.UTF8.GetBytes(CodeText.Disassemble(data, name)));

    private static IEnumerable<Revision> CodeRevisions(GameMakerData data, IEnumerable<UtmtAsset> code, Func<string, string?> source) =>
        code.AsParallel().Select(a => new Revision(a, CodeHash(data, a.Name), source(a.Name))).AsSequential();

    private static IEnumerable<Revision> Revisions(GameMakerData data, string path, string original, Dictionary<UtmtAsset, (string Key, IProjectAsset Item)> assets, Func<string, string?> source)
    {
        foreach (var revision in CodeRevisions(data, assets.Keys.Where(a => a.Type == Code), source)) yield return revision;
        using var hashes = new Fingerprinter(data, path, original);
        foreach (var (asset, (key, _)) in assets.Where(a => a.Key.Type != Code)) yield return Take(hashes, asset, key);
    }

    private static Revision Take(Fingerprinter hashes, UtmtAsset asset, string key) =>
        hashes.Unread(key, asset.Name) is null ? new(asset, hashes.Content(key, asset.Name), null) : new(asset, hashes.Of(key, asset.Name), null, true);

    internal static void StartUtmt(UserData userData, ProjectRecord record, UtmtFolder folder, UtmtAsset[] original, GameMakerData built, Dictionary<string, string> sources) =>
        StartUtmt(userData, record, folder, original, [.. Revisions(built, record.Synced.Path, record.Original.Path, UtmtAssets(built), sources.GetValueOrDefault)], []);

    private static void StartUtmt(UserData userData, ProjectRecord record, UtmtFolder folder, UtmtAsset[] original, Revision[] published, UtmtAsset[] unsupported) =>
        UserData.WriteAllTextAtomic(StatePath(userData, record), JsonSerializer.Serialize(new UtmtState(folder.Hashes, original, published, [.. published.Where(r => r.Source is not null)], unsupported, [])));

    private void LoadUtmt()
    {
        ProjectService.ValidateUtmt(Record, _workspace.Path);
        var state = JsonSerializer.Deserialize<UtmtState>(File.ReadAllText(StatePath(_userData, Record)));
        if (state is not { Hashes: not null, Original: not null, Published: not null, Sources: not null, Unsupported: not null, Unmarked: not null }) throw new InvalidDataException();
        _utmt = state with { Hashes = new(state.Hashes, PathRules.Comparer) };
        _unsupported = [.. state.Unsupported];
        foreach (var revision in state.Sources) _sources[revision.Asset.Name] = revision;
        // The data is already as the last edit left it, so the code of the edits before it is only known once they are undone.
        _replaying = true;
        foreach (var command in _workspace.History.Items.Take(_workspace.History.Position)) RecordUtmt("do", command);
        _replaying = false;
        foreach (var (entry, source) in _sources) SetSource(entry, WithFingerprint(source));
    }

    private Revision? WithFingerprint(Revision? source) => source is not { Fingerprint: null } ? source : _workspace.Data.Code.ByName(source.Asset.Name) is null ? null : source with { Fingerprint = CodeHash(_workspace.Data, source.Asset.Name) };

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Revision> _sources = [];
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<EditCommand, Dictionary<string, Revision?>> _before = [];
    private bool _replaying;
    private bool _sourcesStale; // something other than a code edit may have changed code since the sources were last checked

    private void RecordUtmt(string op, EditCommand command)
    {
        if (command is GroupCommand group)
        {
            foreach (var item in op == "undo" ? group.Items.Reverse() : group.Items) RecordUtmt(op, item);
            return;
        }

        NoteAssets(command);
        if (command is not (EditCodeCommand or EditAssemblyCommand))
        {
            if (command is ResourceListCommand or ObjectEventCommand || command.Touches?.Any(t => t.Type == "CodeEntries") == false) return; // those two only add and remove entries
            _sourcesStale = true;
            // While edits are replayed, a text without a fingerprint cannot be checked against the code any more.
            if (_replaying) foreach (var (entry, source) in _sources) if (source.Fingerprint is null) SetSource(entry, null);
            return;
        }

        var edit = command as EditCodeCommand;
        var before = _before.GetOrCreateValue(command);
        if (op == "undo")
        {
            foreach (var (entry, old) in before) SetSource(entry, WithFingerprint(old));
            before.Clear();
            return;
        }

        // Code compiled again because this edit made or removed a function it calls: its text is still what the user wrote.
        foreach (var entry in edit?.Recompiled ?? [])
        {
            before[entry] = _sources.GetValueOrDefault(entry);
            SetSource(entry, _sourcesStale || _workspace.Data.Code.ByName(entry) is null ? null : before[entry] is { } known ? known with { Fingerprint = _replaying ? null : CodeHash(_workspace.Data, entry) } : null);
        }

        var name = edit?.GlobalEntry ?? command.Args["entry"];
        before.TryAdd(name, _sources.GetValueOrDefault(name));
        SetSource(name, edit is not null && _workspace.Data.Code.ByName(name) is not null ? new(new(Code, name), _replaying ? null : CodeHash(_workspace.Data, name), command.Args["text"]) : null);
    }

    private void SetSource(string entry, Revision? source)
    {
        if (source is null) _sources.TryRemove(entry, out _);
        else _sources[entry] = source;
    }

    // Which assets the edit changes. One that names none of them needs a full comparison, unless a UTMT project cannot hold what it changes at all.
    private void NoteAssets(EditCommand command)
    {
        if (command.Editor is "textureGroups" || command is { Editor: "audioGroups" } and not AudioGroupMoveCommand) _unsupported = _unsupported.Add(new("Groups", ""));
        if (command is SetPropertyCommand { Editor: "rooms" } && command.Args["path"].Contains("Effect", StringComparison.Ordinal)) _unsupported = _unsupported.Add(new("Data", "")); // see UtmtRooms
        if (command is ResourceMoveCommand or VariableCountsCommand or { Editor: "uiLayers" or "filterEffects" } or { Editor: "general", Touches: null })
        {
            _unsupported = _unsupported.Add(new("Data", "")); // the order of a list, the variable counters, UI layers, filters and tags are in no project file
            return;
        }

        if (command.Touches is not { } touches)
        {
            _full = true;
            return;
        }

        var known = touches.Any(t => AssetType(t.Type) is not null && (t.Name is not null || t.Type == "CodeEntries"));
        var lost = touches.Where(t => t.Type is "Timelines" or "Extensions" || !known && t.Type is ("GeneralInfo" or "Options")).Select(t => new UtmtAsset(t.Type, t.Name ?? "")).ToList();
        _full |= !known && lost.Count == 0;
        _unsupported = _unsupported.Union(lost);
    }

    /// <summary>The project's own text of a code entry, or null when it has none or the code was changed some other way since: decompile it then.</summary>
    public string? GetCodeSource(string entry) =>
        _sources.TryGetValue(entry, out var revision) && _workspace.Data.Code.ByName(entry) is not null && revision.Fingerprint == CodeHash(_workspace.Data, entry) ? revision.Source : null;

    private void SaveState(UtmtState state)
    {
        UserData.WriteAllTextAtomic(StatePath(_userData, Record), JsonSerializer.Serialize(state));
        _utmt = state;
    }

    private (string Stamp, UtmtFolder Folder)? _folder;

    private UtmtFolder ReadFolder()
    {
        var stamp = UtmtFolder.Stamp(Folder);
        if (_folder is { } known && known.Stamp == stamp) return known.Folder;
        var folder = UtmtFolder.Read(ProjectFile);
        _folder = (stamp, folder);
        return folder;
    }

    private bool UtmtChanged()
    {
        if (IsBusy || _syncing) return false;
        if (!File.Exists(ProjectFile)) return true;
        try
        {
            var files = ReadFolder().Hashes;
            var known = Tracked.Hashes;
            return files.Any(f => known.GetValueOrDefault(f.Key) != f.Value) || known.Any(f => !files.ContainsKey(f.Key) && UtmtFolder.HashOf(Path.Combine(Folder, f.Key)) != f.Value);
        }
        catch (InvalidOperationException) { return true; } // a file that cannot be read as part of a project, such as one with merge markers
    }

    /// <summary>The project can be read again without losing anything or asking: nothing is unsaved, no script needs a yes, and no other file beside the data file is written.</summary>
    public bool CanReloadUtmtAutomatically => IsUtmt && Settings.OutsideChanges == OutsideChanges.Reload && !IsBusy && !_syncing &&
        !HasPendingWrite && !DataFileChanged && !_workspace.IsDirty && !HasUtmtConflict && _unsupported.Count == 0 && Tracked.Unmarked.Length == 0 &&
        File.Exists(ProjectFile) && ReadsOnlyAssets();

    private bool ReadsOnlyAssets()
    {
        try { return ReadFolder() is { Consent: null, WritesFiles: false }; }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { return false; } // the reload that is offered instead names the file
    }

    // Replaced, never changed: the window reads them while a write runs.
    private ImmutableHashSet<UtmtAsset> _marked = [], _unsupported = [];
    private Dictionary<string, string>? _conflict;

    /// <summary>Edits a UTMT project has no place for. They are only in the data file, and a reload loses them.</summary>
    public IReadOnlyCollection<UtmtAsset> UnsupportedEdits => _unsupported;

    public IReadOnlyCollection<UtmtAsset> MarkedAssets => _marked;

    public bool HasUtmtConflict => _conflict is not null;

    /// <summary>Files changed outside that the last write would have replaced.</summary>
    public IReadOnlyCollection<string> UtmtConflicts => _conflict?.Keys.ToArray() ?? [];

    private bool HasMarkedWrite => _marked.Count > 0 || _utmt is { Unmarked.Length: > 0 } && !Settings.Marked;

    /// <summary>Marks an asset to be written to the project with the next save, changed or not.</summary>
    public void Mark(UtmtAsset asset, bool marked = true)
    {
        ImmutableInterlocked.Update(ref _marked, m => marked ? m.Add(asset) : m.Remove(asset));
        _lastChange = DateTimeOffset.Now;
        Changed?.Invoke();
    }

    // The assets that may differ from the project files, with what they are now (null: gone).
    private Dictionary<UtmtAsset, Revision?> ChangedAssets(Dictionary<UtmtAsset, (string Key, IProjectAsset Item)> assets, ImmutableHashSet<UtmtAsset> marks)
    {
        var prior = Tracked.Published.ToDictionary(r => r.Asset);
        HashSet<UtmtAsset> always = [.. marks];
        HashSet<UtmtAsset> keys = [.. marks, .. Tracked.Unmarked];
        IEnumerable<Revision> now;
        if (_full)
        {
            keys.UnionWith(prior.Keys);
            keys.UnionWith(assets.Keys);
            now = Revisions(_workspace.Data, _workspace.Path, Record.Original.Path, assets, GetCodeSource);
        }
        else
        {
            foreach (var (type, name) in _touched)
                if (type == "CodeEntries" && name is null) keys.UnionWith(prior.Keys.Union(assets.Keys).Where(a => a.Type == Code));
                else if (name is not null && AssetType(type) is { } asset) keys.Add(new(asset, name));
            using var hashes = new Fingerprinter(_workspace.Data, _workspace.Path, Record.Original.Path);
            var present = keys.Where(assets.ContainsKey).ToList();
            now = [.. CodeRevisions(_workspace.Data, present.Where(a => a.Type == Code), GetCodeSource), .. present.Where(a => a.Type != Code).Select(a => new Revision(a, "", null, hashes.Unread(assets[a].Key, a.Name) is not null))];
            always.UnionWith(present.Where(a => a.Type != Code));
        }

        var live = now.ToDictionary(r => r.Asset);
        return keys.Where(k => always.Contains(k) || prior.GetValueOrDefault(k) != live.GetValueOrDefault(k)).ToDictionary(k => k, live.GetValueOrDefault);
    }

    /// <summary>The changed assets the project folder does not have yet, without the ones it cannot hold.</summary>
    public Task<UtmtAsset[]> PendingAssetsAsync(CancellationToken cancellationToken = default) =>
        Exclusive(() => ChangedAssets(UtmtAssets(_workspace.Data), _marked).Keys.Except(_unsupported).ToArray(), cancellationToken);

    /// <summary>Writes over the files listed in <see cref="UtmtConflicts"/>, as long as they are still the ones the user was asked about.</summary>
    public Task<int> OverwriteUtmtAsync(CancellationToken cancellationToken = default) =>
        Exclusive(() => PublishUtmt(_conflict ?? throw new InvalidOperationException(Localizer.Current["utmtText.conflict"]), cancellationToken), cancellationToken);

    /// <summary>
    /// Takes a data file that another program changed as the project's own. Open it again afterwards: the next write compares every asset with the folder and brings
    /// the differences in. What a UTMT project cannot hold stays in the data file only.
    /// </summary>
    public async Task AdoptDataFileAsync(CancellationToken cancellationToken = default)
    {
        if (!DataFileChanged || IsBusy || _syncing || HasPendingWrite || _workspace.IsDirty) throw new InvalidOperationException(Localizer.Current["utmtText.pending"]);
        var identity = await DataFileIdentity.ComputeAsync(_workspace.Path, cancellationToken);
        if (IsBusy || _syncing || HasPendingWrite || _workspace.IsDirty) throw new InvalidOperationException(Localizer.Current["utmtText.pending"]); // edited while the file was read
        SaveState(Tracked with { Unsupported = [.. _unsupported.Add(new("Data", ""))] });
        Record = Record with { Synced = identity, Writing = true };
        _registry.Put(Record);
    }

    /// <summary>The game's own data file the project is built on: the file it was made from while that is unchanged (its audio groups lie beside it), else the kept copy, unpacked into <paramref name="scratch"/>.</summary>
    public async Task<string> OriginalFileAsync(string scratch, CancellationToken cancellationToken = default)
    {
        var original = Record.Original;
        if (File.Exists(original.Path) && string.Equals((await DataFileIdentity.ComputeAsync(original.Path, cancellationToken)).Md5, original.Md5, StringComparison.OrdinalIgnoreCase)) return original.Path;
        return await Task.Run(() => DeltaProject.ExtractOriginal(_userData, Record.Id, scratch), cancellationToken);
    }

    /// <summary>Builds the data file again from the original and the project folder and opens it. <paramref name="discard"/> gives up edits the folder does not have.</summary>
    public async Task<Workspace.Workspace> ReloadUtmtAsync(WorkspaceService service, string? scriptHash = null, bool discard = false, CancellationToken cancellationToken = default)
    {
        if (!IsUtmt || service.Current != _workspace || IsBusy || _syncing || !discard && (HasPendingWrite || _workspace.IsDirty || DataFileChanged || _unsupported.Count > 0 || Tracked.Unmarked.Length > 0))
            throw new InvalidOperationException(Localizer.Current["utmtText.pending"]);
        _workspace.Freeze();
        IsBusy = true;
        try
        {
            await service.Projects.BuildUtmtAsync(Record, _workspace.Path, scriptHash, _workspace.Archive, cancellationToken);
            if (service.Current != _workspace) throw new OperationCanceledException();
            if (discard && !_workspace.DiscardJournal()) throw new IOException(Localizer.Current["utmtText.pending"]);
            var next = await service.ReloadAsync(_workspace);
            next.TakeQueued(_workspace);
            return next;
        }
        catch
        {
            IsBusy = false;
            if (service.Current == _workspace) _workspace.TakeQueued(_workspace);
            throw;
        }
    }
}
