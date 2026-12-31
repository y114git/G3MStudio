using G3MLib.DataFile;
using G3MStudio.Core.Localization;

namespace G3MStudio.Core.Workspace;

public sealed partial class IncludedFiles
{
    /// <summary>Copies the files into the folder. A name that exists is skipped and listed in the result, so nothing is overwritten by accident; a file that cannot be copied is listed as failed and the rest go on.</summary>
    public (IReadOnlyList<string> Added, IReadOnlyList<string> Skipped, IReadOnlyList<string> Failed) Add(IEnumerable<string> sources, string subFolder = "")
    {
        List<string> added = [], skipped = [], failed = [];
        foreach (var source in sources)
        {
            var relative = (subFolder.Length > 0 ? subFolder.TrimEnd('/') + "/" : "") + Path.GetFileName(source);
            try
            {
                var target = Resolve(relative);
                CheckName(target);
                if (File.Exists(target) || Directory.Exists(target) || Archive is not null && ArchiveNameTaken("", target))
                {
                    skipped.Add(relative);
                    continue;
                }

                Directory.CreateDirectory(ParentOf(target));
                Archive?.Include(target);
                File.Copy(source, target);
                added.Add(relative);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                failed.Add(relative);
            }
        }

        return (added, skipped, failed);
    }

    private void CheckName(string target)
    {
        if (Archive?.Reserved(target) == true) throw new InvalidOperationException(Localizer.Current.Format("app.archiveName", ("file", Path.GetFileName(target))));
    }

    private static string ParentOf(string file) => Path.GetDirectoryName(file) ?? throw new InvalidOperationException($"'{file}' has no folder.");

    /// <summary>Overwrites a file with the content of another one; the new content is written beside it first, so a failure keeps the old file.</summary>
    public void Replace(string relative, string source)
    {
        var target = Resolve(relative);
        if (!File.Exists(target)) throw new FileNotFoundException($"'{relative}' does not exist.");
        var temp = $"{target}.{Guid.NewGuid():N}{TempSuffix}";
        try
        {
            using (var input = File.OpenRead(source))
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                input.CopyTo(output);
            Archive?.Include(target);
            File.Move(temp, target, true);
        }
        catch
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // the original error is the one to report
            }

            throw;
        }
    }

    public void Export(string relative, string destination) => File.Copy(Resolve(relative), destination, true);

    public void ExportToFolder(string relative, string folder)
    {
        var source = Resolve(relative);
        var root = Path.GetFullPath(folder);
        var target = Path.Join(root, Relative(source));
        var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        if (HasLinkedParent(target.Replace('/', Path.DirectorySeparatorChar), prefix.Length))
            throw new IOException(Localizer.Current.Format("app.pickExportFailed", ("name", relative)));
        Directory.CreateDirectory(ParentOf(target));
        File.Copy(source, target);
    }

    /// <summary>Renames a file. A name with a separator is relative to the game folder. Throws <see cref="IncludedFileUseException"/> when a sound or the strings use the name, unless <paramref name="force"/>.</summary>
    public async Task<string> RenameAsync(string relative, string newName, GameMakerData? data, bool force)
    {
        var source = Resolve(relative);
        var target = Resolve(RenamePath(relative, newName));
        if (source == target) return Relative(target);
        if (!File.Exists(source)) throw new FileNotFoundException($"'{relative}' does not exist.");
        CheckName(target);
        // A case-only rename ("Mus.ogg" to "mus.ogg") finds the file itself on a case-insensitive disk.
        if ((File.Exists(target) || Directory.Exists(target)) && !string.Equals(source, target, NameCase) ||
            Archive is not null && (ArchiveNameTaken(source, target) || Archive.OccupiedArchiveName(source, target)))
            throw new InvalidOperationException($"'{newName}' already exists.");
        if (!force) CheckUse(relative, data, true);
        if (Archive is null)
        {
            Directory.CreateDirectory(ParentOf(target));
            File.Move(source, target);
        }
        else
            await Archive.EditIncludedAsync(source, target);
        return Relative(target);
    }

    public static string RenamePath(string relative, string newName) => newName.Contains('/', StringComparison.Ordinal) ||
        newName.Contains('\\', StringComparison.Ordinal)
        ? newName
        : Path.Join(Path.GetDirectoryName(relative), newName);

    private static bool ArchiveNameTaken(string source, string target)
    {
        var folder = ParentOf(target);
        var name = Path.GetFileName(target);
        return Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder)
            .Any(entry => Path.GetFileName(entry).Equals(name, StringComparison.OrdinalIgnoreCase) && entry != source);
    }

    /// <summary>Moves the file to the trash folder of the user data (or deletes it when there is none). Same use check as <see cref="RenameAsync"/>.</summary>
    public async Task DeleteAsync(string relative, GameMakerData? data, bool force)
    {
        var source = Resolve(relative);
        if (!File.Exists(source)) throw new FileNotFoundException($"'{relative}' does not exist.");
        if (!force) CheckUse(relative, data, false);
        var trash = home?.Combine("trash", DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture), relative);
        if (Archive is not null)
            await Archive.EditIncludedAsync(source, null, trash);
        else if (trash is not null)
        {
            Directory.CreateDirectory(ParentOf(trash));
            File.Move(source, trash);
        }
        else
            File.Delete(source);
    }

    /// <summary>What refers to the file by name: sounds that stream it, and the string table when a string equals the name.</summary>
    public static IReadOnlyList<string> UsedBy(GameMakerData? data, string relative)
    {
        if (data is null) return [];
        var name = Path.GetFileName(relative);
        bool Same(string? text) => text is not null && (text.Equals(name, StringComparison.OrdinalIgnoreCase) || text.Equals(relative, StringComparison.OrdinalIgnoreCase));
        List<string> uses = [.. (data.Sounds ?? []).Where(s => s is not null && Same(s.File?.Content)).Select(s => s.Name?.Content ?? "")];
        if ((data.Strings ?? []).Any(s => s is not null && Same(s.Content))) uses.Add("strings");
        return uses;
    }

    private static void CheckUse(string relative, GameMakerData? data, bool rename)
    {
        if (UsedBy(data, relative) is { Count: > 0 } uses)
            throw new IncludedFileUseException(rename, $"'{Path.GetFileName(relative)}' is used by {string.Join(", ", uses)}.");
    }
}
