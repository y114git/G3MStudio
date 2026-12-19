using Avalonia.Platform.Storage;

namespace G3MStudio.Mobile;

/// <summary>
/// A file picked from a place without a path (a cloud drive, another app's storage) is used through a copy in the app's cache, so every path-based feature works on it.
/// When the copy is written (a save, an export), it is sent back to the picked file.
/// </summary>
internal static class PickedCopies
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "picked");
    private static readonly Dictionary<string, IStorageFile> Originals = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, CancellationTokenSource> Waiting = new(StringComparer.Ordinal);
    private static FileSystemWatcher? _watcher;

    /// <summary>Told when a copy could not be sent back: the copy's path.</summary>
    public static Action<string>? WriteBackFailed { get; set; }

    /// <summary>The file itself when it has a path; otherwise a copy in the cache (filled from the file when <paramref name="read"/>), or the file when the copy cannot be made.</summary>
    public static async Task<IStorageFile> LocalAsync(IStorageProvider storage, IStorageFile file, bool read)
    {
        if (file.TryGetLocalPath() is not null) return file;
        try
        {
            Start();
            var folder = Directory.CreateDirectory(Path.Combine(Root, Guid.NewGuid().ToString("N")[..8])).FullName;
            var copy = Path.Combine(folder, string.Concat(file.Name.Split(Path.GetInvalidFileNameChars())));
            if (read)
            {
                await using var from = await file.OpenReadAsync();
                await using var to = File.Create(copy);
                await from.CopyToAsync(to);
            }

            lock (Originals) Originals[copy] = file;
            return await storage.TryGetFileFromPathAsync(new Uri(copy)) ?? file;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return file;
        }
    }

    private static void Start()
    {
        if (_watcher is not null) return;
        Directory.CreateDirectory(Root);
        // Copies from earlier runs: a data file can be hundreds of megabytes, and nothing is waiting on them any more.
        foreach (var old in new DirectoryInfo(Root).GetDirectories().Where(d => d.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-2)))
        {
            try
            {
                old.Delete(true);
            }
            catch (IOException e)
            {
                Telemetry.Log(SentryLogLevel.Warning, "picked copy cleanup failed", ("error", e.GetType().Name));
            }
        }
        _watcher = new FileSystemWatcher(Root) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
        _watcher.Changed += (_, e) => Soon(e.FullPath);
        _watcher.Created += (_, e) => Soon(e.FullPath);
        // A save writes a temporary file and moves it over the copy.
        _watcher.Renamed += (_, e) => Soon(e.FullPath);
        _watcher.EnableRaisingEvents = true;
    }

    // Sends the copy back once it has not changed for a moment, so a save in progress is not sent half written.
    private static void Soon(string path)
    {
        lock (Originals) if (!Originals.ContainsKey(path)) return;
        CancellationTokenSource wait;
        lock (Waiting)
        {
            if (Waiting.Remove(path, out var earlier)) { earlier.Cancel(); earlier.Dispose(); }
            Waiting[path] = wait = new CancellationTokenSource();
        }

        _ = Task.Delay(1500, wait.Token).ContinueWith(_ => WriteBackAsync(path), wait.Token, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default).Unwrap();
    }

    private static async Task WriteBackAsync(string path)
    {
        IStorageFile target;
        lock (Originals) target = Originals[path];
        try
        {
            await using var from = File.OpenRead(path);
            await using var to = await target.OpenWriteAsync();
            await from.CopyToAsync(to);
            // Some providers open for writing without cutting the old content off.
            if (to.CanSeek) to.SetLength(from.Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            WriteBackFailed?.Invoke(path);
        }
    }
}
