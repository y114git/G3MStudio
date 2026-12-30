using System.Runtime.CompilerServices;
using G3MLib.DataFile;
using G3MLib.DataFile.Models;
using G3MLib.Modding.Resources;

namespace G3MStudio.Core.Workspace;

/// <summary>Where a sound keeps its audio when the data file does not: an audio group file (audiogroupN.dat) or a streamed file, both beside the data file.</summary>
public enum ExternalKind
{
    Group,
    Streamed,
}

/// <param name="Kind">Which kind of file it is.</param>
/// <param name="Path">The file the audio is expected in, whether or not it is there.</param>
/// <param name="Exists">The file is there.</param>
public sealed record ExternalSource(ExternalKind Kind, string Path, bool Exists);

/// <summary>
/// Finds and reads the audio of sounds that the data file does not hold, for the player, and keeps replaced audio group entries until the file is saved. The audio group reader of G3MLib is kept open per
/// workspace (each group file is opened once and read entry by entry) and is let go when the workspace closes. Streamed files are read only. A replaced group entry is held here in memory and never written
/// on the spot: <see cref="PlanSave"/> hands the writes to the save pipeline, which swaps the new group file in beside the data file. <see cref="Load"/> blocks on file reads, so callers run it off the UI thread.
/// </summary>
public sealed class ExternalAudio : IDisposable
{
    private static readonly ConditionalWeakTable<GameMakerData, ExternalAudio> Registry = [];

    private readonly Workspace _workspace;
    private readonly Lock _gate = new();
    private readonly Dictionary<int, GroupEdit> _edits = [];
    private AudioGroupReader? _reader;
    private string? _readerFile;
    private bool _writing;
    private int _saves;

    public ExternalAudio(Workspace workspace)
    {
        _workspace = workspace;
        Registry.AddOrUpdate(workspace.Data, this);
    }

    // The entries replaced in one group file, by audio id, and the file as it was when the first one was replaced.
    private sealed class GroupEdit(string path, FileStamp? stamp)
    {
        public string Path { get; } = path;

        public FileStamp? Stamp { get; } = stamp;

        public Dictionary<int, byte[]> Replaced { get; } = [];
    }

    /// <summary>What an edit needs to take its replace back: the entry, what was held for it before, and which save it was made before.</summary>
    internal sealed record Staged(int Group, int Id, byte[]? Previous, int Saves);

    /// <summary>Counts every change of the held audio, so an open player knows that its audio is out of date.</summary>
    public int Version { get; private set; }

    /// <summary>Null for a model that no opened workspace registered, such as one a test or a project merge builds by hand.</summary>
    internal static ExternalAudio? Of(GameMakerData data) => Registry.TryGetValue(data, out var found) ? found : null;

    /// <summary>The store of the model, or a clear error for a model that no workspace holds (an audio group edit needs its workspace).</summary>
    internal static ExternalAudio Require(GameMakerData data) => Of(data) ?? throw new InvalidOperationException("This model has no workspace, so audio group files cannot be edited on it.");

    /// <summary>Starts the name of the audio group files written for a run copy, so they never replace the real ones.</summary>
    public const string RunPrefix = "g3mstudio_run_";

    /// <summary>Where the audio of a sound that has none in the data file is, or null when the sound keeps its audio inside the data file or has no audio to look for.</summary>
    public ExternalSource? Locate(GameMakerSound sound) => Path.GetDirectoryName(_workspace.Path) is { } folder && Locate(_workspace.Data, folder, sound) is { Path.Length: > 0 } source ? source : null;

    /// <summary>
    /// Where the audio of a sound of <paramref name="data"/> is when the data file does not hold it, or null when it does or the sound has no audio to look for.
    /// With no <paramref name="folder"/> (a model not read from disk), or a name that leads outside the folder, such a sound gets a source with no path that is not there.
    /// </summary>
    internal static ExternalSource? Locate(GameMakerData data, string? folder, GameMakerSound sound)
    {
        if (sound.AudioFile?.Data is { Length: > 0 }) return null;
        if (sound.GroupID > 0 && sound.AudioID >= 0)
        {
            if (folder is null) return new ExternalSource(ExternalKind.Group, "", false);
            return Beside(folder, GroupFileName(data, sound.GroupID)) is { } group ? new ExternalSource(ExternalKind.Group, group, File.Exists(group)) : new ExternalSource(ExternalKind.Group, "", false);
        }

        if (sound.File?.Content is not { Length: > 0 } file) return null;
        if (folder is null) return new ExternalSource(ExternalKind.Streamed, "", false);
        if (Beside(folder, file) is not { } streamed) return new ExternalSource(ExternalKind.Streamed, "", false);
        if (!File.Exists(streamed) && Path.GetExtension(file).Length == 0 && File.Exists(streamed + ".ogg")) streamed += ".ogg"; // a streamed sound can be named without its ending
        return new ExternalSource(ExternalKind.Streamed, streamed, File.Exists(streamed));
    }

    /// <summary>The bytes of the audio (WAV, OGG or MP3), or null when the file or the entry is not there. A replaced group entry gives the new audio before it is saved.</summary>
    public byte[]? Load(GameMakerSound sound)
    {
        if (Locate(sound) is not { Exists: true } source) return null;
        if (source.Kind == ExternalKind.Streamed) return File.ReadAllBytes(source.Path);
        using (_workspace.Lock.Read()) return Current(sound);
    }

    /// <summary>
    /// The audio of a group entry as the next save writes it: the replaced bytes, else the entry in the file. Takes no model lock, so an edit (which holds the write lock) can call it.
    /// Null when the file or the entry is not there.
    /// </summary>
    internal byte[]? Current(GameMakerSound sound)
    {
        if (Locate(sound) is not { Kind: ExternalKind.Group, Exists: true }) return null;
        lock (_gate)
        {
            if (_edits.TryGetValue(sound.GroupID, out var edit) && edit.Replaced.TryGetValue(sound.AudioID, out var held)) return held;
            if (_writing) return null; // the files are being swapped, and a read now would hold the old one open
            if (_reader is null || _readerFile != _workspace.Path)
            {
                _reader?.Dispose();
#pragma warning disable CA2000 // kept in the field, and let go in Dispose
                (_reader, _readerFile) = (new AudioGroupReader(_workspace.Data, _workspace.Path), _workspace.Path); // the model may have moved with a Save As
#pragma warning restore CA2000
            }

            return _reader.GetAudio(sound, out _)?.ToArray();
        }
    }

    // The data file names its group files only from GameMaker 2024.14 on; older games load audiogroupN.dat.
    private static string? StoredGroupPath(GameMakerData data, int group) => data.AudioGroups is { } groups && group < groups.Count && groups[group]?.Path?.Content is { Length: > 0 } path ? path : null;

    private string? StoredGroupPath(int group) => StoredGroupPath(_workspace.Data, group);

    private static string GroupFileName(GameMakerData data, int group) => StoredGroupPath(data, group) ?? $"audiogroup{group}.dat";

    private string GroupFileName(int group) => GroupFileName(_workspace.Data, group);

    internal HashSet<string> GroupFiles()
    {
        var folder = Path.GetDirectoryName(_workspace.Path) ?? ".";
        var names = new HashSet<string>(PathRules.Comparer);
        for (var group = 1; group < _workspace.Data.AudioGroups.Count; group++)
            if (Beside(folder, GroupFileName(group)) is { } file) names.Add(Path.GetRelativePath(folder, file));
        return names;
    }

    /// <summary>The audio held for the entry of a sound until the next save, or null when none is held.</summary>
    internal byte[]? Held(GameMakerSound sound)
    {
        lock (_gate) return _edits.TryGetValue(sound.GroupID, out var edit) && edit.Replaced.TryGetValue(sound.AudioID, out var held) ? held : null;
    }

    /// <summary>
    /// True when replaced audio waits in a group file the data file does not name. A game loads such a file by its fixed name, so a run copy cannot point at a changed one,
    /// and the run plays the saved audio until the user saves.
    /// </summary>
    public bool RunPlaysSavedAudio
    {
        get
        {
            lock (_gate) return _edits.Keys.Any(group => StoredGroupPath(group) is null);
        }
    }

    /// <summary>True when replaced group entries wait for the next save.</summary>
    public bool HasPending
    {
        get
        {
            lock (_gate) return _edits.Count > 0;
        }
    }

    /// <summary>The group files that hold replaced audio, by file name.</summary>
    public IReadOnlyList<string> PendingFiles
    {
        get
        {
            lock (_gate) return [.. _edits.Values.Select(e => Path.GetFileName(e.Path))];
        }
    }

    private string GroupPath(GameMakerSound sound) => Locate(sound) is { Kind: ExternalKind.Group } source ? source.Path : throw new InvalidOperationException("The audio group file is not there.");

    // Why a save must not use the edit: its file changed on disk after the audio was replaced. Null when it did not.
    private static string? ChangedOutside(GroupEdit edit) => FileStamp.Of(edit.Path) != edit.Stamp
        ? $"{Path.GetFileName(edit.Path)} was changed outside G3MStudio after its audio was replaced. Undo the replace and do it again."
        : null;

    /// <summary>Holds new audio for the entry of a sound until the save. Returns what <see cref="Unstage"/> needs.</summary>
    internal Staged Stage(GameMakerSound sound, byte[] audio)
    {
        var path = GroupPath(sound);
        lock (_gate)
        {
            if (!_edits.TryGetValue(sound.GroupID, out var edit)) _edits[sound.GroupID] = edit = new GroupEdit(path, FileStamp.Of(path));
            edit.Replaced.TryGetValue(sound.AudioID, out var previous);
            edit.Replaced[sound.AudioID] = audio;
            Version++;
            return new Staged(sound.GroupID, sound.AudioID, previous, _saves);
        }
    }

    /// <summary>
    /// Takes a <see cref="Stage"/> back. Before a save that puts back what was held before. After the save the file holds the new audio, so the old audio (<paramref name="before"/>) is held for the next one.
    /// </summary>
    internal void Unstage(GameMakerSound sound, Staged staged, byte[] before)
    {
        lock (_gate)
        {
            var kept = staged.Saves == _saves ? staged.Previous : before;
            _edits.TryGetValue(staged.Group, out var edit);
            if (kept is null)
            {
                if (edit is not null && edit.Replaced.Remove(staged.Id) && edit.Replaced.Count == 0) _edits.Remove(staged.Group);
            }
            else
            {
                if (edit is null)
                {
                    var path = GroupPath(sound);
                    _edits[staged.Group] = edit = new GroupEdit(path, FileStamp.Of(path));
                }

                edit.Replaced[staged.Id] = kept;
            }

            Version++;
        }
    }

    /// <summary>
    /// The writes of a save: one new file per group file that holds replaced audio, built from the file beside the data file. <paramref name="problem"/> says why the save must not go on:
    /// a group file changed on disk after its audio was replaced, so its entry numbers may not match any more.
    /// </summary>
    internal IReadOnlyList<SidecarWrite> PlanSave(out string? problem)
    {
        problem = null;
        lock (_gate)
        {
            List<SidecarWrite> writes = [];
            foreach (var edit in _edits.Values)
            {
                if ((problem = ChangedOutside(edit)) is not null) return [];
                var path = edit.Path;
                var replaced = edit.Replaced.ToDictionary(); // a copy: the player may still ask while the save runs
                writes.Add(new SidecarWrite(path, temp => Build(path, temp, replaced)));
            }

            return writes;
        }
    }

    /// <summary>
    /// The group files that go with a copy of the data file at <paramref name="target"/> while replaced audio waits. Another folder gets every group file the data needs, with the replaced entries in place, under
    /// the same names. A run copy (<paramref name="forRun"/>) gets only the changed ones under <see cref="RunPrefix"/> names, listed in <paramref name="renamed"/> so the copy of the model points at them.
    /// A copy in the same folder cannot hold its own group files: <paramref name="refused"/> is set and nothing is planned. Nothing is planned either when nothing waits.
    /// </summary>
    internal IReadOnlyList<SidecarWrite> PlanCopy(string target, bool forRun, out bool refused, out IReadOnlyDictionary<int, string> renamed, out string? problem)
    {
        (refused, problem) = (false, null);
        var names = new Dictionary<int, string>();
        renamed = names;
        lock (_gate)
        {
            if (_edits.Count == 0 || Path.GetDirectoryName(_workspace.Path) is not { } from) return [];
            var folder = Path.GetDirectoryName(Path.GetFullPath(target)) ?? ".";
            var same = string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(from)), Path.TrimEndingDirectorySeparator(folder), OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
            if (same && !forRun)
            {
                refused = true;
                return [];
            }

            List<SidecarWrite> writes = [];
            var groups = _workspace.Data.AudioGroups;
            for (var group = 1; group < groups.Count; group++)
            {
                _edits.TryGetValue(group, out var edit);
                if (forRun && (edit is null || StoredGroupPath(group) is null)) continue;
                var name = GroupFileName(group);
                var source = Beside(from, name);
                if (source is null || !File.Exists(source)) continue;
                var shown = name;
                if (forRun) names[group] = shown = Path.Combine(Path.GetDirectoryName(name) ?? "", RunPrefix + Path.GetFileName(name));
                if (Beside(folder, shown) is not { } dest) continue;
                if (edit is null)
                {
                    writes.Add(new SidecarWrite(dest, temp => File.Copy(source, temp, overwrite: true)));
                    continue;
                }

                if ((problem = ChangedOutside(edit)) is not null) return [];
                var replaced = edit.Replaced.ToDictionary();
                writes.Add(new SidecarWrite(dest, temp => Build(source, temp, replaced), Backup: !forRun));
            }

            return writes;
        }
    }

    // The new copy of a group file at temp, read back to check it.
    private static void Build(string source, string temp, Dictionary<int, byte[]> replaced)
    {
        using var file = AudioGroupFile.Open(source);
        var count = file.Count;
        foreach (var (id, audio) in replaced)
        {
            if (id >= count) throw new InvalidDataException($"{Path.GetFileName(source)} has {count} entries and none with the number {id}.");
            file.Replace(id, audio);
        }

        file.Save(temp, backup: false);
        using var back = AudioGroupFile.Open(temp);
        if (back.Count != count || replaced.Any(r => !back.GetEntry(r.Key).Span.SequenceEqual(r.Value))) throw new InvalidDataException($"{Path.GetFileName(source)} did not read back the same.");
    }

    /// <summary>Lets go of the open group files and keeps them closed while the save swaps the new ones in (Windows cannot replace a file that is held open).</summary>
    internal void BeginWrite()
    {
        lock (_gate)
        {
            _writing = true;
            _reader?.Dispose();
            _reader = null;
        }
    }

    /// <summary>The save ended. When it worked the files hold the replaced audio, so nothing is pending any more.</summary>
    internal void EndWrite(bool saved)
    {
        lock (_gate)
        {
            _writing = false;
            if (!saved) return;
            _edits.Clear();
            _saves++;
            Version++;
        }
    }

    /// <summary>The sounds of the model that play the entries held for the save, by name.</summary>
    internal IReadOnlyList<string> PendingSounds()
    {
        lock (_gate)
            return [.. (_workspace.Data.Sounds ?? []).Where(s => s is not null && _edits.TryGetValue(s.GroupID, out var edit) && edit.Replaced.ContainsKey(s.AudioID)).Select(s => s.Name?.Content ?? "")];
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _reader?.Dispose();
            _reader = null;
        }
    }

    // A path inside the folder of the data file, or null (a hand-edited name must not reach outside it).
    private static string? Beside(string folder, string name)
    {
        try
        {
            var full = Path.GetFullPath(Path.Combine(folder, name));
            var relative = Path.GetRelativePath(Path.GetFullPath(folder), full);
            // A name may start with two dots (..intro.ogg); only a step up leaves the folder.
            return relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative) ? null : full;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
