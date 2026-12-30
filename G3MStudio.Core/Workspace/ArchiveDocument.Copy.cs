using System.Text.Json;
using G3MStudio.Core.ModPack;

namespace G3MStudio.Core.Workspace;

public sealed partial class ArchiveDocument
{
    // How many documents of this process use a folder: reopening an archive makes the new one before the old one is let go.
    private static readonly Dictionary<string, ArchiveDocument> Holders = new(StringComparer.Ordinal);
    private sealed record Snapshot(string Source, string Outer, DateTime Stamp, Dictionary<string, string> Files);
    private int _holders;
    private ArchiveDocument Owner { get; }
    private Snapshot _snapshot;
    private string Root => Path.Join(_folder, "files");
    private static string Record(string folder) => Path.Join(folder, "archive.json");
    private static Snapshot Read(string folder) => JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(Record(folder))) ?? throw new InvalidDataException();

    private void Remember(Snapshot snapshot)
    {
        UserData.WriteAllTextAtomic(Record(_folder), JsonSerializer.Serialize(snapshot));
        Owner._snapshot = snapshot;
    }

    private static IEnumerable<string> Files(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(root, file));

    private static bool Changed(string root, Snapshot snapshot)
    {
        var names = Files(root).Where(name => snapshot.Files.ContainsKey(name) || !Leftover(name)).ToArray();
        return names.Length != snapshot.Files.Count || names.Any(name => !snapshot.Files.TryGetValue(name, out var hash) || ModPackBuilder.HashFile(Path.Join(root, name)) != hash);
    }

    public bool Pending() => Changed(Root, Owner._snapshot);
    public bool Recover { get; private init; }

    /// <summary>
    /// The extracted entry, moved into a folder named by <paramref name="source"/>: the journal, layout and locks are kept by path, so they are found again
    /// at the next opening and after a crash. The folder goes when the last document lets it go; whether the journal still fits is decided by the file in it.
    /// </summary>
    /// <exception cref="DataFileInUseException">Another window has this archive entry open.</exception>
    public static ArchiveDocument Keep(UserData userData, string source, string outer, string extracted, DateTime stamp, Func<Task<string?>> signingKey)
    {
        source = Path.GetFullPath(source);
        var root = userData.Combine("archives");
        var folder = Path.Join(root, UserData.KeyFor(source));
        var local = Path.Join(folder, "files", Path.GetFileName(extracted));
        lock (Holders)
        {
            if (Holders.TryGetValue(folder, out var live))
            {
                if (live.Source != source || live.Owner._stamp != stamp) throw new DataFileInUseException(local, new IOException());
                return live.Hold();
            }

            Journal.EnsureFree(userData, local);
            Sweep(userData, root);
            var prior = File.Exists(Record(folder)) ? Read(folder) : null;
            if (prior is not null && prior.Source != source) throw new InvalidDataException();
            var pending = prior is not null && Changed(Path.Join(folder, "files"), prior);
            var snapshot = pending && prior is not null ? prior : new Snapshot(source, outer, stamp, []);
            var document = new ArchiveDocument(folder, snapshot, local, signingKey) { Recover = pending, _holders = 1 };
            if (!pending) document.Restore(extracted);
            Holders.Add(folder, document);
            return document;
        }
    }

    public void Restore(string extracted)
    {
        var from = Path.GetDirectoryName(extracted) ?? throw new InvalidDataException();
        var hashes = Files(from).ToDictionary(name => name, name => ModPackBuilder.HashFile(Path.Join(from, name)));
        if (Directory.Exists(Root))
            foreach (var extra in Files(Root).Except(hashes.Keys).ToArray()) File.Delete(Path.Join(Root, extra));
        foreach (var name in hashes.Keys)
        {
            var target = Path.Join(Root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(target) ?? throw new InvalidDataException());
            if (!File.Exists(target) || ModPackBuilder.HashFile(target) != hashes[name]) File.Copy(Path.Join(from, name), target, true);
        }
        Owner._stamp = File.GetLastWriteTimeUtc(Outer);
        Remember(new Snapshot(Source, Outer, Owner._stamp, hashes));
    }

    /// <summary>Keeps the folder while the file is closed for a step that writes its data file itself.</summary>
    public ArchiveDocument Hold()
    {
        lock (Holders)
        {
            ObjectDisposedException.ThrowIf(Owner._holders == 0, this);
            Owner._holders++;
            return new ArchiveDocument(_folder, Owner._snapshot, Local, _signingKey, Owner);
        }
    }

    // Folders that crashes left behind: a data file can be hundreds of megabytes.
    private static void Sweep(UserData userData, string root)
    {
        if (!Directory.Exists(root)) return;
        foreach (var folder in Directory.GetDirectories(root).Where(f => !Holders.ContainsKey(f) && Directory.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-2)))
        {
            try
            {
                if (!File.Exists(Record(folder))) continue;
                var snapshot = Read(folder);
                var files = Path.Join(folder, "files");
                Journal.EnsureFree(userData, Path.Join(files, Path.GetFileName(snapshot.Source)));
                if (!Changed(files, snapshot)) Directory.Delete(folder, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                // open in another window, or held by a scanner: the next open tries again
            }
        }
    }

    public void Dispose()
    {
        lock (Holders)
        {
            if (_released) return;
            _released = true;
            if (--Owner._holders > 0) return;
            Holders.Remove(_folder);
            try
            {
                if (Directory.Exists(_folder) && !Pending()) Directory.Delete(_folder, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // the next open of this archive replaces it, or a later sweep takes it
            }
        }
    }
}
