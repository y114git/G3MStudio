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
    private static readonly Dictionary<string, (long Length, DateTime LastWriteUtc)> Stamps = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, SemaphoreSlim> Gates = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, CancellationTokenSource> Waiting = new(StringComparer.Ordinal);
    private static FileSystemWatcher? _watcher;

    /// <summary>Told when a copy could not be sent back: the copy's path.</summary>
    public static Action<string>? WriteBackFailed { get; set; }

    /// <summary>Whether <paramref name="path"/> is a copy of a picked file that has no path of its own.</summary>
    public static bool IsCopy(string path)
    {
        lock (Originals) return Originals.ContainsKey(path);
    }

    internal static bool InCache(string path) => Path.GetFullPath(path).StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.Ordinal);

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
            else
            {
                await File.Create(copy).DisposeAsync();
            }

            var local = await storage.TryGetFileFromPathAsync(new Uri(copy));
            if (local is null) return file;
            var stamp = Stamp(copy);
            lock (Originals)
            {
                Originals[copy] = file;
                Stamps[copy] = stamp;
            }

            return local;
        }
        catch (Exception e) when (Refused(e))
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
        CancellationToken token;
        lock (Waiting)
        {
            if (Waiting.Remove(path, out var earlier)) { earlier.Cancel(); earlier.Dispose(); }
            // Taken inside the lock: the next change event may dispose this source as soon as the lock is free.
            token = (Waiting[path] = new CancellationTokenSource()).Token;
        }

        _ = Task.Delay(1500, token).ContinueWith(_ => SendAsync(path), token, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default).Unwrap();
    }

    /// <summary>Sends every waiting copy back now: Android may end a backgrounded app before the delay runs out.</summary>
    public static void Flush()
    {
        // Every copy, not only those waiting: a save may have finished before its change event came. An unchanged copy is skipped.
        string[] paths;
        lock (Originals) paths = [.. Originals.Keys];
        lock (Waiting)
        {
            foreach (var wait in Waiting.Values)
            {
                wait.Cancel();
                wait.Dispose();
            }

            Waiting.Clear();
        }

        foreach (var path in paths) _ = SendAsync(path);
    }

    private static (long Length, DateTime LastWriteUtc) Stamp(string path)
    {
        var info = new FileInfo(path);
        return (info.Length, info.LastWriteTimeUtc);
    }

    private static async Task SendAsync(string path)
    {
        if (!await WriteBackAsync(path)) WriteBackFailed?.Invoke(path);
    }

    internal static async Task<bool> WriteBackAsync(string path)
    {
        IStorageFile? target;
        SemaphoreSlim? gate;
        lock (Originals)
        {
            if (!Originals.TryGetValue(path, out target)) return true;
            gate = Gates.TryGetValue(path, out var existing) ? existing : Gates[path] = new SemaphoreSlim(1, 1);
        }

        await gate.WaitAsync();
        try
        {
            if (!File.Exists(path)) return false;
            var current = Stamp(path);
            lock (Originals) if (Stamps.TryGetValue(path, out var last) && last == current) return true;

            // Providers may only finish writing when the stream closes, so the stamp waits for the close
            await CopyToAsync(path, target);

            lock (Originals) Stamps[path] = current;
            return true;
        }
        catch (Exception e) when (Refused(e))
        {
            return false;
        }
        finally
        {
            gate.Release();
        }
    }

    // A cloud provider runs in another app, and its failures (offline, signed out, access withdrawn) arrive as Java exceptions.
    internal static bool Refused(Exception e) => e is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException
#if ANDROID
        or Java.Lang.Throwable
#endif
        ;

    internal static async Task CopyToAsync(string path, IStorageFile target)
    {
        await using var from = File.OpenRead(path);
        await using var to = await target.OpenWriteAsync();
        await from.CopyToAsync(to);
        // Some providers open for writing without cutting the old content off.
        if (to.CanSeek) to.SetLength(from.Length);
    }
}
