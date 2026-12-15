using Avalonia.Platform.Storage;
using G3MStudio.Core.Workspace;

namespace G3MStudio;

/// <summary>The file, save and folder pickers of the app. Each one opens in the folder of the last pick (<see cref="LastFolder"/>) unless the caller names a start, and remembers where it ended.</summary>
internal static class Pick
{
    private static LastFolder? _last;

    /// <summary>The window that owns the user data calls this once; until then (and in tests without a window) the pickers start in their default place.</summary>
    public static void Use(LastFolder last) => _last = last;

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
        if (files.Count > 0) _last?.Remember(files[0].TryGetLocalPath());
        return files;
    }

    public static async Task<IStorageFile?> SaveAsync(IStorageProvider storage, FilePickerSaveOptions options)
    {
        options.SuggestedStartLocation ??= await StartAsync(storage);
        var file = await storage.SaveFilePickerAsync(options);
        if (file is not null) _last?.Remember(file.TryGetLocalPath());
        return file;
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
        if (folders.Count > 0) _last?.Remember(folders[0].TryGetLocalPath());
        return folders;
    }
}
