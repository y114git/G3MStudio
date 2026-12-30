using Avalonia.Platform.Storage;
using G3MStudio.Core.Workspace;
using G3MStudio.Localization;

namespace G3MStudio;

/// <summary>The file, save and folder pickers of the app. Each one opens in the folder of the last pick (<see cref="LastFolder"/>) unless the caller names a start, and remembers where it ended.</summary>
internal static class Pick
{
    private static LastFolder? _last;
    private static WeakReference<MainWindow>? _window; // weak: a static must not keep a closed window and its language bindings alive

    /// <summary>The window that owns the user data calls this once; until then (and in tests without a window) the pickers start in their default place.</summary>
    public static void Use(LastFolder last, MainWindow? window = null)
    {
        (_last, _window) = (last, window is null ? null : new(window));
    }

    /// <summary>
    /// Sends what was just written to a picked file that has no path of its own, and throws with the reason when it did not arrive.
    /// Whoever writes a picked file awaits this before it reports success. Nothing to do for a file with a path.
    /// </summary>
    public static async Task DeliverAsync(string path)
    {
        if (await PickedCopies.WriteBackAsync(path) is not null) throw new IOException(Loc.Current.Format("app.pickExportFailed", ("name", Path.GetFileName(path))));
    }

    private static void Tell(Core.Notifications.NotificationLevel level, string text)
    {
        if (_window?.TryGetTarget(out var window) == true) window.Notify(level, text);
    }

#if MOBILE
    // Files of a cloud drive or another app have no path: they are used through a copy that is sent back when written.
    private static async Task<IReadOnlyList<IStorageFile>> LocalAsync(IStorageProvider storage, IReadOnlyList<IStorageFile> files, bool read)
    {
        if (files.All(f => f.TryGetLocalPath() is not null)) return files;
        var window = _window?.TryGetTarget(out var target) == true ? target : null;
        var settings = window?.Workspaces.Settings.Current;
        // Copies that unsent changes or a project still name are kept too.
        if (window is not null)
        {
            try
            {
                await PickedCopies.CleanAsync(window.Workspaces.UserData, [window.Workspaces.Current?.Path, window.Workspaces.Current?.Archive?.Outer, settings?.ApkKeyPath, .. settings?.ApkGames.Values.Select(o => o.Path) ?? [], .. window.Workspaces.Projects.Registry.Projects.Select(p => p.ArchiveSource)]);
            }
            catch (Exception e) when (PickedCopies.Refused(e))
            {
                // An unreadable archive record can still name a pick. Leave all copies for the next cleanup.
            }
        }
        var local = await Task.WhenAll(files.Select(f => PickedCopies.LocalAsync(storage, f, read)));
        if (local.Any(f => f.TryGetLocalPath() is not null && !files.Contains(f))) Tell(Core.Notifications.NotificationLevel.Info, Loc.Current["app.pickCopied"]);
        return local;
    }
#endif

    // Finding the paths can wait for another app, so it happens off the UI thread; what follows reads them from PickedPaths.
    private static Task FindPathsAsync(IReadOnlyList<IStorageItem> items) => Task.Run(() =>
    {
        foreach (var item in items) _ = item.TryGetLocalPath();
    });

    // A phone picker can hand over a file of a cloud or app storage that has no path; every caller then stops, so one message here says why.
    private static void Check(IEnumerable<IStorageItem> items)
    {
        if (items.Any(i => i.TryGetLocalPath() is null)) Tell(Core.Notifications.NotificationLevel.Warning, Loc.Current["app.pickNotLocal"]);
    }

    private static async Task<IStorageFolder?> StartAsync(IStorageProvider storage) =>
        _last?.Current is { } folder ? await storage.TryGetFolderFromPathAsync(folder) : null;

    public static async Task<IReadOnlyList<IStorageFile>> FilesAsync(IStorageProvider storage, FilePickerOpenOptions options)
    {
        options.SuggestedStartLocation ??= await StartAsync(storage);
#if MOBILE
        // Phone pickers filter by MIME type, and data.win, .yymps or .g3mpack have none: a filter would hide them all.
        options.FileTypeFilter = null;
#endif
        var files = await storage.OpenFilePickerAsync(options);
        await FindPathsAsync(files);
        if (files.Count > 0) _last?.Remember(files[0].TryGetLocalPath());
#if MOBILE
        files = await LocalAsync(storage, files, read: true);
#endif
        Check(files);
        return files;
    }

    public static async Task<IStorageFile?> SaveAsync(IStorageProvider storage, FilePickerSaveOptions options)
    {
        options.SuggestedStartLocation ??= await StartAsync(storage);
#if MOBILE
        NameOnce(options);
#endif
        var file = await storage.SaveFilePickerAsync(options);
        if (file is not null) await FindPathsAsync([file]);
        if (file is not null) _last?.Remember(file.TryGetLocalPath());
#if MOBILE
        if (file is not null) file = (await LocalAsync(storage, [file], read: false))[0];
#endif
        if (file is not null) Check([file]);
        return file;
    }

    // Android's picker adds the default extension also to a suggested name that already ends with it ("game-modded.apks.apks").
    internal static void NameOnce(FilePickerSaveOptions options)
    {
        if (options.DefaultExtension is { } extension && options.SuggestedFileName?.EndsWith("." + extension.TrimStart('.'), StringComparison.OrdinalIgnoreCase) == true)
            options.DefaultExtension = null;
    }

    /// <summary>
    /// The local path of a picked folder without a separator at the end. Some pickers add one when the folder was opened rather than selected;
    /// the folder's name then reads as empty and a check that a file lies inside the folder fails.
    /// </summary>
    public static string? FolderPath(IStorageFolder folder) => folder.TryGetLocalPath() is { } path ? Path.TrimEndingDirectorySeparator(path) : null;

    public static async Task<IReadOnlyList<IStorageFolder>> FoldersAsync(IStorageProvider storage, FolderPickerOpenOptions options)
    {
        options.SuggestedStartLocation ??= await StartAsync(storage);
        var folders = await storage.OpenFolderPickerAsync(options);
        await FindPathsAsync(folders);
        Check(folders);
        if (folders.Count > 0) _last?.Remember(folders[0].TryGetLocalPath());
        return folders;
    }
}
