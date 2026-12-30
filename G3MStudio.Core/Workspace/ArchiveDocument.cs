using System.Security.Cryptography;
using G3MLib.Packages;
using G3MStudio.Core.Localization;

namespace G3MStudio.Core.Workspace;

public sealed partial class ArchiveDocument : IDisposable
{
    private readonly string _folder;
    private readonly Func<Task<string?>> _signingKey;
    // Every file of the folder as it came out of the archive or last went into it: what differs, or is new, is written back.
    private Dictionary<string, FileStamp?> _known = new(StringComparer.Ordinal);
    private bool _released;
    private DateTime _stamp;

    private ArchiveDocument(string folder, string source, string outer, string local, DateTime stamp, Func<Task<string?>> signingKey)
    {
        (_folder, _stamp, _signingKey) = (folder, stamp, signingKey);
        (Source, Outer, Local) = (Path.GetFullPath(source), outer, local);
    }

    public string Outer { get; }
    public string Source { get; }
    public string Local { get; }

    /// <summary>Null while the archive is as read or last written. Otherwise another program changed it, and the action accepts writing the entry into what it holds now.</summary>
    internal Action? OutsideChange()
    {
        var found = File.GetLastWriteTimeUtc(Outer);
        return found == _stamp || !File.Exists(Outer) ? null : () => _stamp = found;
    }

    /// <summary>False for another format than ZIP and APK, or a password protected archive: nothing can be written into it.</summary>
    public bool CanWrite()
    {
        using var output = new ArchivePaths();
        try
        {
            output.Output(Source);
            return true;
        }
        catch (InvalidDataException)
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

                if (File.GetLastWriteTimeUtc(Outer) != _stamp) throw new IOException();
                var written = Directory.GetFiles(_folder, "*", SearchOption.AllDirectories)
                    .Where(f => f == Local || !Leftover(f) && (!_known.TryGetValue(f, out var was) || was != FileStamp.Of(f))).ToList();
                foreach (var file in written)
                {
                    var entry = file == Local ? target : Path.Join(Path.GetDirectoryName(target), Path.GetRelativePath(_folder, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(entry) ?? throw new InvalidDataException());
                    File.Copy(file, entry, true);
                }

                await output.CommitAsync();
                _stamp = File.GetLastWriteTimeUtc(Outer);
                foreach (var file in written) _known[file] = FileStamp.Of(file);
            });
            return writeBack is null || await writeBack(Outer) is not { } error ? null : Localizer.Current.Format(error, ("name", Path.GetFileName(Outer)));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException or CryptographicException)
        {
            return Localizer.Current.Format(failure, ("name", Path.GetFileName(Outer)));
        }
    }

    // Backups and half written files Studio puts beside a data file are not the user's.
    private static bool Leftover(string file) => IncludedFiles.IsTemporary(file) || Path.GetExtension(file).ToUpperInvariant() is ".BAK" or ".TMP" or ".PART";
}
