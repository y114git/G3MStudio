namespace G3MStudio.Core.Workspace;

public sealed partial class ArchiveDocument
{
    // How many documents of this process use a folder: reopening an archive makes the new one before the old one is let go.
    private static readonly Dictionary<string, int> Holders = new(StringComparer.Ordinal);

    /// <summary>
    /// The extracted entry, moved into a folder named by <paramref name="source"/>: the journal, layout and locks are kept by path, so they are found again
    /// at the next opening and after a crash. The folder goes when the last document lets it go; whether the journal still fits is decided by the file in it.
    /// </summary>
    /// <exception cref="DataFileInUseException">Another window has this archive entry open.</exception>
    public static ArchiveDocument Keep(UserData userData, string source, string outer, string extracted, DateTime stamp, Func<Task<string?>> signingKey)
    {
        var root = userData.Combine("archives");
        var folder = Path.Join(root, UserData.KeyFor(source));
        var local = Path.Join(folder, Path.GetFileName(extracted));
        lock (Holders)
        {
            if (!Holders.ContainsKey(folder))
            {
                Journal.EnsureFree(userData, local);
                Sweep(userData, root);
                if (Directory.Exists(folder)) Directory.Delete(folder, true); // left by a crash; the archive is what counts
            }

            var from = Path.GetDirectoryName(extracted) ?? "";
            var known = new Dictionary<string, FileStamp?>(StringComparer.Ordinal);
            foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                var target = Path.Join(folder, Path.GetRelativePath(from, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target) ?? folder);
                // A file another document of this entry reads keeps its write time, so its save does not take this opening for an outside change.
                if (!Holds(target, file)) File.Copy(file, target, true);
                known[target] = FileStamp.Of(target);
            }

            Holders[folder] = Holders.GetValueOrDefault(folder) + 1;
            return new ArchiveDocument(folder, source, outer, local, stamp, signingKey) { _known = known };
        }
    }

    /// <summary>Keeps the folder while the file is closed for a step that writes its data file itself.</summary>
    public ArchiveDocument Hold()
    {
        lock (Holders)
        {
            Holders[_folder]++;
            return new ArchiveDocument(_folder, Source, Outer, Local, _stamp, _signingKey) { _known = _known };
        }
    }

    private static bool Holds(string target, string content)
    {
        if (!File.Exists(target) || new FileInfo(target).Length != new FileInfo(content).Length) return false;
        using var a = File.OpenRead(target);
        using var b = File.OpenRead(content);
        return System.Security.Cryptography.SHA256.HashData(a).AsSpan().SequenceEqual(System.Security.Cryptography.SHA256.HashData(b));
    }

    // Folders that crashes left behind: a data file can be hundreds of megabytes.
    private static void Sweep(UserData userData, string root)
    {
        if (!Directory.Exists(root)) return;
        foreach (var folder in Directory.GetDirectories(root).Where(f => !Holders.ContainsKey(f) && Directory.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-2)))
        {
            try
            {
                foreach (var file in Directory.GetFiles(folder)) Journal.EnsureFree(userData, file);
                Directory.Delete(folder, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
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
            if (--Holders[_folder] > 0) return;
            Holders.Remove(_folder);
            try
            {
                if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // the next open of this archive replaces it, or a later sweep takes it
            }
        }
    }
}
