using System.Text.RegularExpressions;
using G3MStudio.Core.Localization;
using G3MStudio.Core.Packages;

namespace G3MStudio.Core.Workspace;

/// <summary>The single Explorer entry (Game group) that opens the folder view of the loose files next to the data file.</summary>
public sealed class IncludedFilesEntry
{
    public static readonly IncludedFilesEntry Instance = new();

    private IncludedFilesEntry()
    {
    }

    public override string ToString() => ResourceTypes.IncludedFilesName;
}

/// <summary>One loose file below the data file folder. <see cref="Path"/> is relative and uses forward slashes.</summary>
public sealed record IncludedFile(string Path, long Size, DateTime Modified)
{
    public string Name => System.IO.Path.GetFileName(Path);

    public string Kind => System.IO.Path.GetExtension(Path).ToLowerInvariant() switch
    {
        ".ogg" or ".wav" or ".mp3" or ".flac" => "audio",
        ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp" => "images",
        ".json" or ".txt" or ".xml" or ".ini" or ".csv" or ".md" or ".yaml" or ".yml" => "text",
        ".dll" or ".so" or ".dylib" => "libraries",
        _ => "other",
    };
}

/// <summary>The result of <see cref="IncludedFiles.Scan"/>: the files, and whether the scan stopped at the limit.</summary>
public sealed record IncludedScan(IReadOnlyList<IncludedFile> Files, bool Truncated);

/// <summary>
/// The loose files that ship next to a data file (GameMaker Included Files). These are writes to the game folder, not edits of the data file,
/// so they are not on the undo stack; a delete moves the file to the trash folder in the user data, which is the way back. Every path is checked to stay inside the folder.
/// A rename or delete of a file that a sound or the strings refer to by name throws <see cref="IncludedFileUseException"/> unless forced.
/// </summary>
public sealed partial class IncludedFiles(string dataFile, UserData? home = null)
{
    public const int MaxFiles = 10_000;

    public string Root { get; private init; } = Path.GetDirectoryName(Path.GetFullPath(dataFile)) ?? throw new ArgumentException("The data file has no folder.", nameof(dataFile));

    /// <summary>When set, changes stay in the working copy until the archive is saved.</summary>
    public ArchiveDocument? Archive { get; init; }

    /// <summary>The folder as the user knows it: inside the archive, not in the working copy.</summary>
    public string Shown => Archive is null ? Root : Archive.PackageRoot is { } root && PathRules.Same(root, Root) ? Archive.Outer : Path.GetDirectoryName(Archive.Source) ?? Archive.Outer;

    public IncludedFiles? PackageFiles()
    {
        if (Archive?.PackageRoot is { } root && !PathRules.Same(root, Root))
            return new IncludedFiles(dataFile, home) { Root = root, Archive = Archive };
        if (Path.GetFileName(Root) != "assets" || Path.GetDirectoryName(Root) is not { } folder ||
            !folder.EndsWith("_apk", StringComparison.Ordinal) || !File.Exists(Path.Combine(folder, ApkPackage.MarkerName))) return null;
        return new IncludedFiles(dataFile, home) { Root = folder };
    }

    public bool IsApkRuntimeFile(string relative) =>
        (Archive?.PackageRoot is { } root && PathRules.Same(Root, root) || File.Exists(Path.Join(Root, ApkPackage.MarkerName))) &&
        G3MLib.Packages.ApkPackage.IsRuntimeEntry(relative.Replace('\\', '/'));

    public bool IsUnpackedApk => Archive is null && ApkPackage.FolderOf(dataFile) is not null;

    [GeneratedRegex(@"^audiogroup\d+\.dat$", RegexOptions.IgnoreCase)]
    internal static partial Regex AudioGroupName();

    // File names are case-sensitive on Linux only.
    private static readonly StringComparison NameCase = PathRules.Comparison;

    private const string TempSuffix = ".g3mtmp";

    /// <summary>A file Studio puts beside the data file for a while: the copy of a test run, or a write that has not replaced its target yet.</summary>
    public static bool IsTemporary(string path) =>
        Path.GetFileName(path).Equals("g3mstudio_run.tmp", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(path).StartsWith(ExternalAudio.RunPrefix, StringComparison.OrdinalIgnoreCase) || path.EndsWith(TempSuffix, StringComparison.OrdinalIgnoreCase) || path.EndsWith(SavePipeline.NextSuffix, StringComparison.OrdinalIgnoreCase);

    // The data file, its backups ("data.win.bak") and the files Studio writes beside it are not loose game files; "data.winter.txt" is.
    private bool Hidden(string full)
    {
        var name = Path.GetFileName(full);
        var data = Path.GetFileName(dataFile);
        return name.Equals(ApkPackage.MarkerName, NameCase) || name.Equals(data, NameCase) || name.StartsWith(data + ".", NameCase) || IsTemporary(name) || AudioGroupName().IsMatch(name);
    }

    public IncludedScan Scan(int limit = MaxFiles)
    {
        var files = new List<IncludedFile>();
        var pending = new Stack<string>([Root]);
        while (pending.Count > 0)
        {
            var folder = pending.Pop();
            try
            {
                foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
                {
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue; // a link could lead out of the game folder
                    if (entry is DirectoryInfo) pending.Push(entry.FullName);
                    else if (entry is FileInfo file && !Hidden(file.FullName))
                    {
                        if (files.Count >= limit) return new IncludedScan(Sorted(files), true);
                        files.Add(new IncludedFile(Relative(file.FullName), file.Length, file.LastWriteTime));
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // an unreadable folder is skipped; the rest is still listed
            }
        }

        return new IncludedScan(Sorted(files), false);
    }

    private static List<IncludedFile> Sorted(List<IncludedFile> files) => [.. files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)];

    private string Relative(string full) => Path.GetRelativePath(Root, full).Replace('\\', '/');

    /// <summary>The full path of a relative one, refused when it leaves the game folder (UTMT-FILE-14).</summary>
    public string Resolve(string relative)
    {
        var parts = relative.Split(['/', '\\']);
        if (parts.Any(part => part is "" or "." or ".." || part.Contains(':', StringComparison.Ordinal) || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new InvalidOperationException($"'{relative}' is outside the game folder and was not used.");
        var full = Path.GetFullPath(Path.Join(Root, Path.Combine(parts)));
        if (PathRules.Same(full, dataFile)) throw new InvalidOperationException(Localizer.Current["included.openData"]);
        // A root folder such as C:\ already ends with the separator.
        var prefix = Path.EndsInDirectorySeparator(Root) ? Root : Root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, NameCase) || Hidden(full) || HasLinkedParent(full, prefix.Length)) throw new InvalidOperationException($"'{relative}' is outside the game folder and was not used.");
        return full;
    }

    // A folder that is a link could lead out of the game folder (Scan skips them for the same reason).
    private static bool HasLinkedParent(string full, int rootLength)
    {
        for (var i = full.IndexOf(Path.DirectorySeparatorChar, rootLength); i > 0; i = full.IndexOf(Path.DirectorySeparatorChar, i + 1))
        {
            var folder = new DirectoryInfo(full[..i]);
            if (folder.Exists && folder.Attributes.HasFlag(FileAttributes.ReparsePoint)) return true;
        }

        return false;
    }
}

/// <summary>A rename or delete of an included file is refused because a sound or a string names it; the owner may go on.</summary>
public sealed class IncludedFileUseException(bool rename, string message)
    : RiskyRefusalException(rename ? "risky.includedRenameTitle" : "risky.includedDeleteTitle", rename ? "risky.includedRename" : "risky.includedDelete", message);
