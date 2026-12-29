using G3MLib.Packages;
using G3MStudio.Core.Localization;

namespace G3MStudio.Core.Workspace;

public sealed partial class ArchiveDocument(string folder, string source, string outer, string local, DateTime stamp, Func<Task<string?>> signingKey) : IDisposable
{
    private readonly string _folder = folder;
    private bool _released;
    private DateTime _stamp = stamp;
    public string Outer { get; } = outer;
    public string Source { get; } = Path.GetFullPath(source);
    public string Local { get; } = local;

    /// <summary>Null while the archive is as read or last written. Otherwise another program changed it, and the action accepts writing the entry into what it holds now.</summary>
    internal Action? OutsideChange()
    {
        var found = File.GetLastWriteTimeUtc(Outer);
        return found == _stamp || !File.Exists(Outer) ? null : () => _stamp = found;
    }

    internal async Task<SaveResult> WriteAsync(SavePipeline pipeline, IReadOnlyList<SidecarWrite> sidecars, SaveResult result)
    {
        var failure = "app.pickWriteBackFailed";
        try
        {
            var key = ArchivePaths.IsApkPath(Source) ? await signingKey() ?? throw new OperationCanceledException() : null;
            await Task.Run(async () =>
            {
                using var output = new ArchivePaths { SigningKey = () => key ?? throw new OperationCanceledException() };
                string target;
                try { target = output.Output(Source); }
                catch (InvalidDataException)
                {
                    failure = "app.archiveReadOnly"; // another format, or password protected
                    throw;
                }

                if (File.GetLastWriteTimeUtc(Outer) != _stamp) throw new IOException();
                File.Copy(Local, target, true);
                foreach (var sidecar in sidecars)
                {
                    var relative = Path.GetRelativePath(Path.GetDirectoryName(Local) ?? throw new InvalidDataException(), sidecar.Target);
                    if (Path.IsPathRooted(relative) || relative.StartsWith("..", StringComparison.Ordinal)) throw new InvalidDataException();
                    var entry = Path.Join(Path.GetDirectoryName(target), relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(entry) ?? throw new InvalidDataException());
                    File.Copy(sidecar.Target, entry, true);
                }

                await output.CommitAsync();
                _stamp = File.GetLastWriteTimeUtc(Outer);
            });
            if (pipeline.WriteBack is null || await pipeline.WriteBack(Outer) is not { } error) return result;
            return result with { Saved = false, Failure = SaveFailure.WriteBack, Message = Localizer.Current.Format(error, ("name", Path.GetFileName(Outer))) };
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
        {
            return result with { Saved = false, Failure = SaveFailure.WriteBack, Message = Localizer.Current.Format(failure, ("name", Path.GetFileName(Outer))) };
        }
    }
}
