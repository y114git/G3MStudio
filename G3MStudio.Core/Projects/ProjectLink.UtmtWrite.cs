using System.Collections.Immutable;
using G3MLib.DataFile.Models;
using G3MLib.DataFile.Project;
using G3MStudio.Core.Localization;
using G3MStudio.Core.Workspace;

namespace G3MStudio.Core.Projects;

public sealed partial class ProjectLink
{
    // The files one write changes: their new content (null: removed), their hashes on disk now, and every file's hash afterwards.
    private sealed class UtmtWrite(string folder, Dictionary<string, string> known, Dictionary<string, string>? approved)
    {
        public Dictionary<string, byte[]?> Changes { get; } = new(PathRules.Comparer);
        public Dictionary<string, string> Current { get; } = new(PathRules.Comparer);
        public Dictionary<string, string> Hashes { get; } = new(known, PathRules.Comparer);
        public Dictionary<string, string> Conflicts { get; } = new(PathRules.Comparer);

        public void Add(string relative, byte[]? content)
        {
            var now = UtmtFolder.HashOf(UtmtFolder.Under(folder, relative));
            var next = content is null ? null : UtmtFolder.Hash(content);
            if (next is null) Hashes.Remove(relative);
            else Hashes[relative] = next;
            if (now == next) return;
            if (now != known.GetValueOrDefault(relative) && approved?.GetValueOrDefault(relative) != (now ?? "")) Conflicts[relative] = now ?? "";
            if (now is not null) Current[relative] = now;
            Changes[relative] = content;
        }
    }

    private int PublishUtmt(Dictionary<string, string>? approved, CancellationToken cancellationToken)
    {
        var state = Tracked;
        var assets = UtmtAssets(_workspace.Data);
        var marks = _marked; // the user can mark more while this runs
        var changed = ChangedAssets(assets, marks);
        var published = state.Published.ToDictionary(r => r.Asset);
        var folder = ReadFolder();
        var files = folder.Assets.ToDictionary(f => f.Asset);
        var owners = folder.Assets.SelectMany(a => a.Files.Select(f => (File: f, a.Asset))).ToDictionary(p => p.File, p => p.Asset, PathRules.Comparer);
        var write = new UtmtWrite(Folder, state.Hashes, approved);
        List<UtmtAsset> unsupported = [], unmarked = [], selected = [];
        var written = 0;
        foreach (var (key, revision) in changed)
        {
            var exists = assets.ContainsKey(key);
            if (exists ? key.Type == nameof(SerializableAssetType.ParticleSystem) || revision is not { Fingerprint: not null, Unread: false } : state.Original.Contains(key)) unsupported.Add(key);
            else if (!exists && !files.ContainsKey(key)) published.Remove(key);
            else if (Settings.Marked && !marks.Contains(key)) unmarked.Add(key);
            else selected.Add(key);
        }

        var scratch = Directory.CreateTempSubdirectory().FullName;
        try
        {
            Dictionary<UtmtAsset, (string Stage, UtmtFile File)> exported = [];
            Dictionary<UtmtAsset, string> sources = [];
            // An export reads audio from one folder: beside the data file, or beside the game's own one when the data file is built somewhere else.
            foreach (var place in selected.Where(assets.ContainsKey).GroupBy(k => assets[k].Item is GameMakerSound sound && OnlyBesideOriginal(sound) ? Record.Original.Path : _workspace.Path))
                StageUtmt(Path.Combine(scratch, place.Key == _workspace.Path ? "built" : "original"), place.Key, place.Select(k => (k, assets[k].Item)), exported, sources, cancellationToken);
            foreach (var key in selected)
            {
                var (stage, fresh) = exported.GetValueOrDefault(key);
                var mapped = fresh is null && assets.ContainsKey(key) ? null : UtmtFolder.Map(Folder, stage, files.GetValueOrDefault(key), fresh, sources.GetValueOrDefault(key));
                // The place of its files may be taken: by another asset with a file of that name, or by a file the project uses for something else. A folder the project excludes is never read.
                if (mapped is null || mapped.Any(f => f.Value is not null && folder.Excludes(f.Key)) || mapped.Keys.Any(f => folder.Protected.Contains(f) || owners.TryGetValue(f, out var owner) && owner != key))
                {
                    unsupported.Add(key);
                    continue;
                }

                foreach (var (relative, content) in mapped) write.Add(relative, content);
                if (changed[key] is { } value) published[key] = value;
                else published.Remove(key);
                written++;
            }
        }
        finally { CopyPackage.TryDelete(scratch); }

        _conflict = write.Conflicts.Count > 0 ? write.Conflicts : null;
        if (_conflict is not null) throw new IOException(Localizer.Current["utmtText.conflict"]);
        cancellationToken.ThrowIfCancellationRequested();
        var next = state with { Hashes = write.Hashes, Published = [.. published.Values], Unsupported = [.. _unsupported.Except(changed.Keys), .. unsupported], Unmarked = [.. unmarked] };
        if (write.Changes.Count > 0) UtmtFolder.Publish(Folder, _userData.Combine("projects", Record.Id, "publishes"), write.Changes, write.Current, () => SaveState(next));
        else SaveState(next);
        UtmtPublished(marks);
        return written;
    }

    private void UtmtPublished(ImmutableHashSet<UtmtAsset> marks)
    {
        _unsupported = [.. Tracked.Unsupported];
        ImmutableInterlocked.Update(ref _marked, m => m.Except(marks));
        _full = false;
        if (Record.Writing) SetWriting(false);
        _touched.Clear();
        if (!_sourcesStale) return;
        foreach (var entry in _sources.Keys.AsParallel().Where(e => GetCodeSource(e) is null).ToList()) _sources.TryRemove(entry, out _);
        _sourcesStale = false;
    }

    private bool OnlyBesideOriginal(GameMakerSound sound) =>
        ExternalAudio.Locate(_workspace.Data, Path.GetDirectoryName(_workspace.Path), sound) is { Exists: false } &&
        ExternalAudio.Locate(_workspace.Data, Path.GetDirectoryName(Record.Original.Path), sound) is { Exists: true };

    // The audio files beside the data file, copied along with it: without them the sounds would be taken from beside the original.
    private void CopyAudio(string from, string to)
    {
        foreach (var source in _workspace.Data.Sounds.Where(s => s is not null).Select(s => ExternalAudio.Locate(_workspace.Data, from, s)).OfType<ExternalSource>().Where(s => s.Exists).Select(s => s.Path).Distinct(PathRules.Comparer))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, source));
            if (File.Exists(target)) continue;
            Directory.CreateDirectory(UtmtFolder.Parent(target));
            File.Copy(source, target);
        }
    }

    // Writes the assets to an empty folder. One whose code cannot be shown as text is left out.
    private void StageUtmt(string stage, string dataFile, IEnumerable<(UtmtAsset Key, IProjectAsset Item)> assets, Dictionary<UtmtAsset, (string Stage, UtmtFile File)> exported, Dictionary<UtmtAsset, string> sources,
        CancellationToken cancellationToken)
    {
        var main = Path.Combine(stage, UtmtProjectImporter.MainFileName);
        var context = new ProjectContext(_workspace.Data, dataFile, dataFile, main, Record.Name);
        foreach (var (key, item) in assets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item is GameMakerCode code)
            {
                try
                {
                    sources[key] = GetCodeSource(key.Name) ?? CodeText.Decompile(_workspace.Data, key.Name);
                }
                catch (Exception e) when (e is InvalidOperationException or ArgumentException or NullReferenceException or IndexOutOfRangeException)
                {
                    continue;
                }

                context.UpdateCodeSource(code, sources[key]);
            }

            context.MarkAssetForExport(item);
        }

        if (!context.HasUnexportedAssets) return;
        context.Export(true);
        // A streamed sound is exported under the name of its audio file, but an import looks for the name of the asset.
        foreach (var file in UtmtFolder.Read(main).Assets.Where(f => f.Asset.Type == nameof(SerializableAssetType.Sound) && f.Files.Length == 1))
            if (_workspace.Data.Sounds.FirstOrDefault(s => s?.Name?.Content == file.Asset.Name)?.File?.Content is { Length: > 0 } name)
            {
                var json = Path.Combine(stage, file.Path);
                var audio = Path.Combine(UtmtFolder.Parent(json), Path.GetFileName(name.Contains('.', StringComparison.Ordinal) ? name : name + ".ogg"));
                if (File.Exists(audio)) File.Move(audio, Path.ChangeExtension(json, Path.GetExtension(audio)));
            }

        foreach (var file in UtmtFolder.Read(main).Assets)
            if (file.Asset.Type != nameof(SerializableAssetType.Sound) || file.Files.Length > 1) exported.Add(file.Asset, (stage, file)); // a sound without its audio file stops the whole build
    }
}
