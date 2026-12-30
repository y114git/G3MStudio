using System.Security.Cryptography;
using G3MLib.Packages;
using G3MStudio.Core.ModPack;
using G3MStudio.Core.Localization;

namespace G3MStudio.Core.Workspace;

public sealed partial class ArchiveDocument : IDisposable
{
    private readonly string _folder;
    private readonly Func<Task<string?>> _signingKey;
    // Every file of the folder as it came out of the archive or last went into it: what differs, or is new, is written back.
    private bool _released;
    private DateTime _stamp;

    private ArchiveDocument(string folder, Snapshot snapshot, string local, Func<Task<string?>> signingKey, ArchiveDocument? owner = null)
    {
        (_folder, _snapshot, _stamp, _signingKey, Owner) = (folder, snapshot, snapshot.Stamp, signingKey, owner ?? this);
        (Source, Outer, Local) = (snapshot.Source, snapshot.Outer, local);
    }

    public string Outer { get; }
    public string Source { get; }
    public string Local { get; }

    /// <summary>Null while the archive is as read or last written. Otherwise another program changed it, and the action accepts writing the entry into what it holds now.</summary>
    public Action? OutsideChange()
    {
        var found = File.GetLastWriteTimeUtc(Outer);
        return found == Owner._stamp || !File.Exists(Outer) ? null : () => Owner._stamp = found;
    }

    /// <summary>False for another format than ZIP and APK, or a password protected archive: nothing can be written into it.</summary>
    public bool CanWrite()
    {
        using var output = new ArchivePaths();
        try
        {
            var target = output.Output(Source);
            return Matches(output, target);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal async Task<SaveResult> WriteAsync(SavePipeline pipeline, SaveResult result) =>
        await PushAsync(pipeline.WriteBack) is { } message ? result with { Saved = false, Failure = SaveFailure.WriteBack, Message = message } : result;

    /// <summary>
    /// Writes the data file and every other file of the folder that changed or was added into the archive, then sends the archive on through
    /// <paramref name="writeBack"/>. Null when it arrived, otherwise the message that says why not.
    /// </summary>
    public async Task<string?> PushAsync(Func<string, Task<string?>>? writeBack)
    {
        var failure = "app.pickWriteBackFailed";
        try
        {
            using var held = Hold();
            var previous = Owner._snapshot;
            var hashes = new Dictionary<string, string>(previous.Files);
            var key = ArchivePaths.IsApkPath(Source) ? await _signingKey() ?? throw new OperationCanceledException() : null;
            await Task.Run(async () =>
            {
                using var output = new ArchivePaths { SigningKey = () => key ?? throw new OperationCanceledException() };
                string target;
                try { target = output.Output(Source); }
                catch (InvalidDataException)
                {
                    failure = "app.archiveReadOnly";
                    throw;
                }

                if (!Matches(output, target)) throw new IOException();
                var files = Files(Root).ToHashSet(StringComparer.Ordinal);
                if (previous.Files.Keys.Any(name => !files.Contains(name))) throw new IOException();
                foreach (var name in files)
                {
                    var file = Path.Join(Root, name);
                    if (file != Local && !Modified(name)) continue;
                    var entry = file == Local ? target : Path.Join(Path.GetDirectoryName(target), name);
                    Directory.CreateDirectory(Path.GetDirectoryName(entry) ?? throw new InvalidDataException());
                    File.Copy(file, entry, true);
                    hashes[name] = ModPackBuilder.HashFile(entry);
                }

                await output.CommitAsync();
                Owner._stamp = File.GetLastWriteTimeUtc(Outer);
            });
            if (writeBack is not null && await writeBack(Outer) is { } error)
                return Localizer.Current.Format(error, ("name", Path.GetFileName(Outer)));
            Remember(previous with { Stamp = Owner._stamp, Files = hashes });
            return null;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException or CryptographicException)
        {
            return Localizer.Current.Format(failure, ("name", Path.GetFileName(Outer)));
        }
    }

    private bool Matches(ArchivePaths output, string target) =>
        File.GetLastWriteTimeUtc(Outer) == Owner._stamp && output.ExistingOutputs().Any(path => Path.GetFullPath(path) == Path.GetFullPath(target));

    private bool Modified(string name) => Owner._snapshot.Files.TryGetValue(name, out var hash)
        ? ModPackBuilder.HashFile(Path.Join(Root, name)) != hash : !Leftover(name);

    internal List<SidecarWrite> CopyChanges(string target)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(target));
        List<SidecarWrite> writes = [];
        foreach (var name in Files(Root))
        {
            var source = Path.Join(Root, name);
            if (source == Local || !Modified(name)) continue;
            var path = Path.Join(folder, name);
            if (PathRules.Same(path, target)) throw new IOException();
            writes.Add(new(path, temp => File.Copy(source, temp)));
        }
        return writes;
    }

    // Backups and half written files Studio puts beside a data file are not the user's.
    private static bool Leftover(string file) => IncludedFiles.IsTemporary(file) || Path.GetExtension(file).ToUpperInvariant() is ".BAK" or ".TMP" or ".PART";
}
