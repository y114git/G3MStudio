using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Platform.Storage;
using G3MStudio.Core.Workspace;

namespace G3MStudio;

/// <summary>
/// A file picked from a place without a path (a cloud drive, another app's storage) is used through a copy in the app's own storage, so every path-based feature works on it.
/// The copy reaches the picked file only through <see cref="WriteBackAsync"/>, which whoever wrote the copy awaits: nothing is sent in the background.
/// What is known about a copy is kept beside its folder, so it still holds after Android has ended the app.
/// </summary>
internal static partial class PickedCopies
{
    /// <param name="Copy">The path of the copy.</param>
    /// <param name="Bookmark">What opens the picked file again in another run.</param>
    /// <param name="Original">The hash of the picked file as last read or written; null for a new file of a save picker.</param>
    /// <param name="Writing">The hash being written into the picked file: set while that file may hold half of it, with its old content in the backup.</param>
    /// <param name="Settled">A file of the folder written after this holds something the picked file has not.</param>
    /// <param name="Document">The address of the picked file: every pick of it makes another copy.</param>
    private sealed record Info(string Copy, string? Bookmark, string? Original, string? Writing, DateTime Settled, string Document);

    /// <summary>What the writer needs of a picked file; a bookmark opens it again in another run.</summary>
    internal sealed record Picked(string Document, string Name, Func<Task<Stream>> OpenRead, Func<Task<Stream>> OpenWrite, Func<Task<string?>> Bookmark, Func<Task> Release)
    {
        public static Picked Of(IStorageFile file) => new(file.Path.ToString(), file.Name, file.OpenReadAsync, file.OpenWriteAsync,
            () => file.CanBookmark ? file.SaveBookmarkAsync() : Task.FromResult<string?>(null),
            () => file is IStorageBookmarkItem kept ? kept.ReleaseBookmarkAsync() : Task.CompletedTask);
    }

    private static readonly Dictionary<string, Picked> Handles = new(StringComparer.Ordinal);
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly SemaphoreSlim Unpacking = new(1, 1);

    internal static string Root { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "picked");

    /// <summary>Opens the picked file a bookmark of an earlier run stands for.</summary>
    internal static Func<string, Task<Picked?>>? OpenBookmark { get; set; }

    /// <summary>Bookmarks of this run and earlier ones open through <paramref name="storage"/>.</summary>
    internal static void Use(IStorageProvider storage) => OpenBookmark = async bookmark => await storage.OpenFileBookmarkAsync(bookmark) is { } file ? Picked.Of(file) : null;

    /// <summary>What a new run of the app starts with: no picked file is held.</summary>
    internal static void Forget()
    {
        lock (Handles) Handles.Clear();
    }

    internal static bool InCache(string path) => Path.GetFullPath(path).StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    /// <summary>Whether <paramref name="path"/> is a copy of a picked file that has no path of its own.</summary>
    public static bool IsCopy(string path) => Read(path) is not null;

    /// <summary>Whether something written into the folder of this copy has not reached the picked file.</summary>
    public static bool Pending(string path) => Read(path) is { } info && Changed(info);

    /// <summary>The address of the picked file a copy stands for; null for other paths.</summary>
    internal static string? DocumentOf(string path) => Read(path)?.Document;

    /// <summary>The hash of the picked file of a copy as last read or written: it changes when another app changes that file. Empty when it cannot be told.</summary>
    internal static string ContentOf(string path) => Read(path)?.Original ?? "";

    /// <summary>An earlier copy of the same picked file whose changes have not reached it, so that picking the file again comes back to them.</summary>
    internal static async Task<string?> PendingCopyOfAsync(string path, UserData userData)
    {
        if (Read(path) is not { } info) return null;
        await Gate.WaitAsync();
        try
        {
            var old = await Task.Run(() => All().FirstOrDefault(other => other.Document == info.Document && other.Copy != info.Copy &&
                File.Exists(other.Copy) && (Changed(other) || Journal.HasRecords(userData, other.Copy))));
            if (old is null) return null;
            Picked? fresh;
            lock (Handles)
            {
                if (!Handles.TryGetValue(info.Copy, out fresh)) return old.Copy;
                Handles[old.Copy] = fresh;
            }

            // A new grant replaces an expired bookmark, without accepting any outside file changes.
            Store(old with { Bookmark = await fresh.Bookmark() });
            return old.Copy;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Whether two paths name one file: one path, or two copies of one picked file.</summary>
    internal static bool SameFile(string a, string b) => PathRules.Same(Path.GetFullPath(a), Path.GetFullPath(b)) || Read(a)?.Document is { } document && Read(b)?.Document == document;

    /// <summary>The file itself when it has a path; otherwise a copy (filled from the file when <paramref name="read"/>), or the file when the copy cannot be made.</summary>
    public static async Task<IStorageFile> LocalAsync(IStorageProvider storage, IStorageFile file, bool read)
    {
        if (file.TryGetLocalPath() is not null) return file;
        Use(storage);
        try
        {
            return await storage.TryGetFileFromPathAsync(new Uri(await CopyAsync(Picked.Of(file), read))) ?? file;
        }
        catch (Exception e) when (Refused(e))
        {
            return file;
        }
    }

    /// <summary>Makes the copy of a picked file and returns its path.</summary>
    internal static async Task<string> CopyAsync(Picked file, bool read)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Root, Guid.NewGuid().ToString("N")[..8])).FullName;
        var copy = Path.Combine(folder, string.Concat(file.Name.Split(Path.GetInvalidFileNameChars())));
        var hash = read ? await FetchAsync(file, copy) : null;
        if (!read) await File.Create(copy).DisposeAsync();
        Store(new Info(copy, null, hash, null, DateTime.UtcNow, file.Document));
        lock (Handles) Handles[copy] = file;
        return copy;
    }

    /// <summary>
    /// Writes the copy into the picked file and reads it back. Null when it arrived, or when <paramref name="path"/> is no copy of a picked file (a copy
    /// whose record cannot be read is one, and fails);
    /// otherwise the key of the message that says why not. The old content is kept until the new one is confirmed.
    /// </summary>
    internal static async Task<string?> WriteBackAsync(string path)
    {
        await Gate.WaitAsync();
        try
        {
            if (Read(path, out var lost) is not { } info)
            {
#if MOBILE
                if (!lost) Mobile.Device.Index(path); // a file moved into place is not in the system's file pickers until it is reported
#endif
                return lost ? "app.pickLinkLost" : null;
            }
            if (await HandleAsync(info) is not { } original) return "app.pickLinkLost";
            var content = await HashAsync(path);
            info = await BookmarkAsync(info, original);
            if (info.Writing is not null) info = await RepairAsync(info, original);
            var backup = Backup(info);
            // After a write that could not be undone, the backup still holds the last whole file: it stays.
            var found = info.Writing is null ? await FetchAsync(original, backup) : await HashAsync(original);
            if (found != content)
            {
                if (info.Original is not null && found != info.Original) return "app.pickWriteBackFailed"; // another app changed it
                info = info with { Writing = content };
                Store(info);
                try
                {
                    await CopyToAsync(path, original.OpenWrite);
                    if (await HashAsync(original) != content) throw new IOException("The picked file does not read back as written.");
                }
                catch (Exception e) when (Refused(e))
                {
                    await CopyToAsync(backup, original.OpenWrite);
                    if (await HashAsync(original) == await HashAsync(backup)) Store(info with { Writing = null });
                    throw;
                }
            }

            Store(info with { Original = content, Writing = null, Settled = DateTime.UtcNow });
            File.Delete(backup);
            return null;
        }
        catch (Exception e) when (Refused(e))
        {
            return "app.pickWriteBackFailed";
        }
        finally
        {
            Gate.Release();
        }
    }

    // A raw replacement has no overwrite dialog. Refuse before changing the local file.
    internal static async Task<string?> CheckAsync(string path)
    {
        if (!InCache(path)) return null;
        if (Read(path, out var lost) is not { } info) return lost ? "app.pickLinkLost" : null;
        try
        {
            if (await HandleAsync(info) is not { } file) return "app.pickLinkLost";
            return info.Original is null || await HashAsync(file) == info.Original ? null : "save.changedRefused";
        }
        catch (Exception e) when (Refused(e))
        {
            return "app.pickWriteBackFailed";
        }
    }

    /// <summary>Null while the picked file is as last read or written. Otherwise another app changed it, and the action accepts overwriting what it holds now.</summary>
    internal static async Task<Action?> ChangedAsync(string path)
    {
        await Gate.WaitAsync();
        try
        {
            if (Read(path) is not { } info || info.Original is null || await HandleAsync(info) is not { } original) return null;
            // Before a save changes the copy: an interrupted write can only be recognized while the copy holds what was being written.
            if (info.Writing is not null) info = await RepairAsync(info, original);
            var found = await HashAsync(original);
            return found == info.Original || found == await HashAsync(path) ? null : () => Store(info with { Original = found });
        }
        catch (Exception e) when (Refused(e))
        {
            return null; // the write itself reports it
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>The copy became the open file: it can be written again after a restart.</summary>
    internal static async Task KeepAsync(string path)
    {
        await Gate.WaitAsync();
        try
        {
            if (Read(path) is not { } info || await HandleAsync(info) is not { } original) return;
            info = await BookmarkAsync(info, original);
            if (!Changed(info)) Store(info with { Settled = DateTime.UtcNow }); // in use: its age for the cleanup starts over
        }
        catch (Exception e) when (Refused(e))
        {
            Telemetry.Log(SentryLogLevel.Warning, "picked file bookmark failed", ("error", e.GetType().Name));
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>The user dropped the unsaved changes: the copy holds the picked file again, so a later save does not carry them there.</summary>
    internal static async Task DiscardAsync(string path)
    {
        await Gate.WaitAsync();
        try
        {
            // A new file of a save picker, or one with a backup, has nothing to go back to: it stays as it is, and nothing sends it.
            if (Read(path) is not { Original: not null, Writing: null } info || !Changed(info) || await HandleAsync(info) is not { } original) return;
            var fetched = Folder(info) + ".found";
            var hash = await FetchAsync(original, fetched);
            File.Move(fetched, path, overwrite: true);
            Store(info with { Original = hash, Settled = DateTime.UtcNow });
        }
        catch (Exception e) when (Refused(e))
        {
            Telemetry.Log(SentryLogLevel.Warning, "picked copy discard failed", ("error", e.GetType().Name));
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Everything in the folder of this copy is where it belongs (an apk that was unpacked, or sent after a build).</summary>
    internal static void Settle(string inside)
    {
        if (!InCache(inside)) return;
        var folder = Path.Combine(Root, Path.GetRelativePath(Root, inside).Split(Path.DirectorySeparatorChar)[0]);
        if (Load(folder + ".json") is { } info) Store(info with { Settled = DateTime.UtcNow });
    }

    /// <summary>
    /// Runs a step that puts into the folder of a copy only what its picked file already holds (unpacking a package), so nothing there waits to be sent, also when
    /// the step fails or is cancelled. One at a time: a second open must not take the files of the first for changes of the user.
    /// </summary>
    internal static async Task<T> UnpackAsync<T>(string inside, Func<T> unpack, CancellationToken cancellationToken)
    {
        await Unpacking.WaitAsync(cancellationToken);
        var sent = false;
        try
        {
            sent = !Pending(inside);
            return await Task.Run(unpack, cancellationToken);
        }
        finally
        {
            if (sent) Settle(inside);
            Unpacking.Release();
        }
    }

    /// <summary>Lets go of the picked files that are not open: those that matter later open again from their bookmarks.</summary>
    internal static void Trim(string open)
    {
        lock (Handles)
            foreach (var copy in Handles.Keys.ToList())
                if (copy != open && (Read(copy) is not { } info || info.Bookmark is not null || !Changed(info)))
                    Handles.Remove(copy);
    }

    /// <summary>Deletes copies of earlier days that hold nothing of their own: a data file can be hundreds of megabytes. <paramref name="used"/> are the files in use.</summary>
    internal static async Task CleanAsync(UserData userData, params string?[] used)
    {
        if (!Directory.Exists(Root)) return;
        await Gate.WaitAsync();
        try
        {
            var all = await Task.Run(() => All().ToList());
            var kept = await Task.Run(() => ArchiveDocument.Undelivered(userData).Concat(used).ToList());
            foreach (var info in all)
            {
                var folder = Folder(info);
                if (info.Settled > DateTime.UtcNow.AddDays(-2) || info.Writing is not null || kept.Any(u => u?.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal) == true)) continue;
                lock (Handles) if (Handles.ContainsKey(info.Copy)) continue;
                try
                {
                    if (await Task.Run(() => Changed(info) || Journal.HasRecords(userData, info.Copy))) continue;
                    if (Directory.Exists(folder)) await Task.Run(() => Directory.Delete(folder, true));
                    File.Delete(folder + ".json");
                    // The system keeps only so many permissions; one shared with another copy of the same file stays.
                    if (info.Bookmark is { } bookmark && OpenBookmark is { } open && !all.Any(i => i != info && i.Bookmark == bookmark) && await open(bookmark) is { } file)
                        await file.Release();
                }
                catch (Exception e) when (Refused(e))
                {
                    Telemetry.Log(SentryLogLevel.Warning, "picked copy cleanup failed", ("error", e.GetType().Name));
                }
            }

            // A pick that failed half way left a folder that no record knows.
            foreach (var folder in Directory.GetDirectories(Root).Where(f => !File.Exists(f + ".json") && Directory.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-2)))
            {
                try
                {
                    await Task.Run(() => Directory.Delete(folder, true));
                }
                catch (Exception e) when (Refused(e))
                {
                    Telemetry.Log(SentryLogLevel.Warning, "picked copy cleanup failed", ("error", e.GetType().Name));
                }
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    private static string Folder(Info info) => Path.GetDirectoryName(info.Copy) ?? "";

    private static string Backup(Info info) => Folder(info) + ".backup";

    private static bool Changed(Info info) => Directory.Exists(Folder(info))
        && Directory.EnumerateFiles(Folder(info), "*", SearchOption.AllDirectories).Any(f => File.GetLastWriteTimeUtc(f) > info.Settled);

    private static Info? Read(string path) => Read(path, out _);

    private static Info? Read(string path, out bool lost)
    {
        lost = false;
        var full = Path.GetFullPath(path);
        if (Path.GetDirectoryName(full) is not { } folder || Path.GetDirectoryName(folder) != Root) return null;
        var info = Load(folder + ".json");
        lost = info is null;
        return info?.Copy == full ? info : null;
    }

    private static Info? Load(string record)
    {
        try
        {
            return File.Exists(record) ? JsonSerializer.Deserialize<Info>(File.ReadAllText(record)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static IEnumerable<Info> All() => Directory.Exists(Root) ? Directory.EnumerateFiles(Root, "*.json").Select(Load).OfType<Info>() : [];

    // Moved into place, so a record is never read half written.
    private static void Store(Info info)
    {
        var record = Folder(info) + ".json";
        File.WriteAllText(record + ".new", JsonSerializer.Serialize(info));
        File.Move(record + ".new", record, overwrite: true);
    }

    private static async Task<Picked?> HandleAsync(Info info)
    {
        lock (Handles) if (Handles.TryGetValue(info.Copy, out var held)) return held;
        if (info.Bookmark is null || OpenBookmark is null) return null;
        try
        {
            var file = await OpenBookmark(info.Bookmark);
            if (file is not null) lock (Handles) Handles[info.Copy] = file;
            return file;
        }
        catch (Exception e) when (Refused(e))
        {
            return null;
        }
    }

    private static async Task<Info> BookmarkAsync(Info info, Picked original)
    {
        if (info.Bookmark is not null || await original.Bookmark() is not { } bookmark) return info;
        info = info with { Bookmark = bookmark };
        Store(info);
        return info;
    }

    // A cloud provider runs in another app, and its failures (offline, signed out, access withdrawn) arrive as Java exceptions.
    internal static bool Refused(Exception e) => e is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException
#if ANDROID
        or Java.Lang.Throwable
#endif
        ;

    private static Task<string> HashAsync(Stream stream) => Task.Run(() => Convert.ToHexString(SHA256.HashData(stream)));

    private static async Task<string> HashAsync(string path)
    {
        await using var stream = File.OpenRead(path);
        return await HashAsync(stream);
    }

    private static async Task<string> HashAsync(Picked file)
    {
        await using var stream = await file.OpenRead();
        return await HashAsync(stream);
    }

    private static async Task<string> FetchAsync(Picked file, string path)
    {
        await using var from = await file.OpenRead();
        await using var to = File.Create(path);
        using var hash = SHA256.Create();
        await using var stream = new CryptoStream(to, hash, CryptoStreamMode.Write);
        await from.CopyToAsync(stream);
        await stream.FlushFinalBlockAsync();
        return Convert.ToHexString(hash.Hash ?? throw new IOException());
    }

    internal static async Task CopyToAsync(string path, Func<Task<Stream>> openWrite)
    {
        await using var from = File.OpenRead(path);
        await using var to = await openWrite();
        await from.CopyToAsync(to);
        // Some providers open for writing without cutting the old content off.
        if (to.CanSeek) to.SetLength(from.Length);
    }
}
