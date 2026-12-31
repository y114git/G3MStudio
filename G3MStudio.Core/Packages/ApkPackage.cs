using System.IO.Compression;
using System.Security.Cryptography;
using Signing = G3MLib.Packages.ApkPackage;
using System.Text.Json;
using G3MStudio.Core.Localization;
using G3MStudio.Core.Workspace;
using QuestPatcher.Axml;
using G3MLib.Packages;

namespace G3MStudio.Core.Packages;

public sealed record ApkEdits(string Package = "", string Version = "", int? Code = null, string Label = "");

/// <summary>
/// An Android package opened for editing: its files are unpacked into a folder next to it, the data file in there opens like any other,
/// and a build writes "name-modded.apk" from the untouched original with every file changed, added or deleted in the folder, signed again.
/// </summary>
public static partial class ApkPackage
{
    internal const string MarkerName = ".g3mapk.json";

    // The file as it was unpacked. Size is negative for an entry the folder cannot hold (see Extract).
    private sealed record Entry(long Size, long Ticks, uint Crc);

    // Contents tells the package apart from another one saved later under its name.
    private sealed record Manifest(string Apk, Dictionary<string, Entry> Entries, string? Contents = null, string? Part = null);

    /// <summary>What the settings of an unpacked game are kept under: its package name, which a new version keeps.</summary>
    public static string GameId(string folder)
    {
        var manifest = Path.Combine(folder, AndroidManifest);
        if (!File.Exists(manifest)) return folder;
        using var stream = File.OpenRead(manifest);
        return ManifestNames(stream).Package ?? folder;
    }

    /// <summary>False when a package built with these settings installs over the original app, which then has to have the same signature.</summary>
    public static bool Alongside(string id, string suffix, ApkEdits? edits) => Renamed(id, suffix, edits) != id;

    public static bool IsApk(string path) => Split(path) || path.EndsWith(".apk", StringComparison.OrdinalIgnoreCase);

    public static string FolderFor(string apk) => Path.Join(Path.GetDirectoryName(Path.GetFullPath(apk)), Path.GetFileNameWithoutExtension(apk) + "_apk");

    // game.apk and game.xapk side by side want the same folder: the second one gets its full name in it.
    private static string OwnFolderFor(string apk) => Path.GetFullPath(apk) + "_apk";

    private static StringComparison PathCase => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static string OutputFor(string apk) => Path.Join(Path.GetDirectoryName(Path.GetFullPath(apk)), Path.GetFileNameWithoutExtension(apk) + "-modded" + Path.GetExtension(apk));

    /// <summary>The unpacked folder a file lies in, or null when it is not inside one.</summary>
    public static string? FolderOf(string path)
    {
        for (var dir = Path.GetDirectoryName(Path.GetFullPath(path)); dir is not null; dir = Path.GetDirectoryName(dir))
            if (Read(dir) is not null) return dir;
        return null;
    }

    // The entries DataFile looks for.
    private static bool IsGameData(string entry) => entry.StartsWith("assets/", StringComparison.Ordinal) && entry.LastIndexOf('/') == "assets".Length
        && (entry.EndsWith(".droid", StringComparison.OrdinalIgnoreCase) || entry == "assets/data.win");

    // Far above any real manifest: the reader holds it whole in memory.
    private const int MaxManifest = 16 * 1024 * 1024;

    /// <summary>The package name an AndroidManifest.xml declares, the name of its split when it is one, and its version code.</summary>
    public static (string? Package, string? Split, int? Code) ManifestNames(Stream manifest)
    {
        using var buffer = new MemoryStream(); // the reader seeks
        var chunk = new byte[81920];
        for (int read; (read = manifest.Read(chunk)) > 0;)
        {
            if (buffer.Length + read > MaxManifest) throw new InvalidDataException(Localizer.Current["apkText.directoryDamaged"]);
            buffer.Write(chunk, 0, read);
        }

        buffer.Position = 0;
        var root = AxmlLoader.LoadDocument(buffer);
        string? Value(string name) => root.Attributes.FirstOrDefault(a => a.Name == name && a.Namespace is null)?.Value as string;
        return (Value("package"), Value("split"), root.Attributes.FirstOrDefault(a => a.Name == "versionCode" && a.Namespace == AndroidNamespace)?.Value as int?);
    }

    /// <summary>The GameMaker data file of an unpacked folder: assets/game.droid in an Android build.</summary>
    public static string? DataFile(string folder)
    {
        var assets = Path.Combine(folder, "assets");
        if (!Directory.Exists(assets)) return null;
        var main = Path.Combine(assets, "game.droid");
        return File.Exists(main) ? main : Directory.EnumerateFiles(assets).Where(file => IsGameData("assets/" + Path.GetFileName(file)))
            .OrderByDescending(file => file.EndsWith(".droid", StringComparison.OrdinalIgnoreCase)).ThenBy(file => file, StringComparer.Ordinal).FirstOrDefault();
    }

    /// <summary>Unpacks the package, or keeps the folder of an earlier unpack of it so its edits stay.</summary>
    public static string Unpack(string apk, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        apk = Path.GetFullPath(apk);
        // Only a marker that names this package makes a folder its own: the other folder name of game.apk is the plain one of game.apk.xapk.
        bool Ours(string candidate) => Read(candidate)?.Apk.Equals(apk, PathCase) == true;
        var folder = Ours(OwnFolderFor(apk)) ? OwnFolderFor(apk) : FolderFor(apk);
        if (!Ours(folder) && Read(folder) is not null) folder = OwnFolderFor(apk);
        if (Ours(folder) && Read(folder) is { } earlier)
        {
            CheckContents(earlier, folder);
            return folder;
        }

        var temporary = Path.Join(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".apk");
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) throw new IOException(Localizer.Current.Format("apkText.folderExists", ("folder", folder)));
        try
        {
            var part = Split(apk) ? ExtractGame(apk, temporary, cancellationToken) : null;
            var entries = Extract(part is null ? apk : temporary, Directory.CreateDirectory(folder).FullName + Path.DirectorySeparatorChar, progress, cancellationToken);
            File.WriteAllText(Path.Combine(folder, MarkerName), JsonSerializer.Serialize(new Manifest(Path.GetFileName(apk), entries, ContentsOf(apk), part)));
            return folder;
        }
        catch
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); // it was new or empty, and half a package left here would stop the next try
            throw;
        }
        finally
        {
            if (Split(apk)) File.Delete(temporary);
        }
    }

    private static string ContentsOf(string apk)
    {
        using var stream = File.OpenRead(apk);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var entry in ZipRewrite.Read(stream)) hash.AppendData(System.Text.Encoding.UTF8.GetBytes($"{entry.Name}\n{entry.Crc}\n{entry.Size}\n"));
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void CheckContents(Manifest manifest, string folder)
    {
        if (manifest.Contents is { } contents && contents != ContentsOf(manifest.Apk))
            throw new InvalidOperationException(Localizer.Current.Format("apkText.changed", ("name", Path.GetFileName(manifest.Apk)), ("folder", folder)));
    }

    private static Dictionary<string, Entry> Extract(string apk, string root, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        using var zip = ZipFile.OpenRead(apk);
        var done = 0;
        foreach (var entry in zip.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.FullName.EndsWith('/') || Signing.IsSignature(entry.FullName) || entry.Name.Equals(MarkerName, StringComparison.OrdinalIgnoreCase)) continue;
            if (entries.ContainsKey(entry.FullName)) throw new InvalidDataException(Localizer.Current["apkText.directoryDamaged"]); // readers would not agree on which of the two counts
            var target = Path.GetFullPath(Path.Combine(root, entry.FullName));
            // Exact comparison: on case-sensitive systems a sibling folder may differ only in case.
            if (!target.StartsWith(root, StringComparison.Ordinal)) throw new InvalidDataException(Localizer.Current.Format("apkText.entryOutside", ("entry", entry.FullName)));
            // Shrunk packages have names that differ only in case, and names some systems cannot store. A build takes those from the original.
            if (File.Exists(target) || entry.FullName.Split('/').Any(part => part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            {
                entries[entry.FullName] = new Entry(-1, 0, entry.Crc32);
                continue;
            }

            new FileInfo(target).Directory?.Create();
            entry.ExtractToFile(target);
            File.SetLastWriteTimeUtc(target, DateTime.UtcNow); // packages give every file one old date, so a file copied over this one would look unchanged
            var file = new FileInfo(target);
            entries[entry.FullName] = new Entry(file.Length, file.LastWriteTimeUtc.Ticks, entry.Crc32);
            progress?.Report(++done / (double)zip.Entries.Count);
        }

        return entries;
    }

    /// <summary>
    /// Writes the modded package and returns its path. <paramref name="certificatePem"/> holds the certificate and its RSA or EC key.
    /// A <paramref name="packageSuffix"/> such as ".mod" renames the app, so it installs beside the original instead of updating it.
    /// </summary>
    public static async Task<string> BuildAsync(string folder, string certificatePem, string packageSuffix = "", ApkEdits? edits = null, CancellationToken cancellationToken = default)
    {
        var manifest = Read(folder) ?? throw new InvalidOperationException(Localizer.Current.Format("apkText.notUnpacked", ("folder", folder)));
        CheckContents(manifest, folder);
        var output = OutputFor(manifest.Apk);
        var temp = $"{output}.{Guid.NewGuid():N}.tmp";
        try
        {
            if (Split(manifest.Apk)) await BuildPartsAsync(folder, manifest, temp, certificatePem, (packageSuffix, edits), cancellationToken);
            else
            {
                WriteUnsigned(folder, manifest, temp, packageSuffix, edits, cancellationToken);
                await Signing.SignAsync(temp, certificatePem, cancellationToken);
            }
            File.Move(temp, output, overwrite: true);
            return output;
        }
        finally
        {
            File.Delete(temp);
            File.Delete(temp + ".xml");
        }
    }

    /// <summary>The package in its original order without its old signature: unchanged files copied as they are, changed ones from the folder, new ones at the end.</summary>
    private static void WriteUnsigned(string folder, Manifest manifest, string temp, string packageSuffix, ApkEdits? edits, CancellationToken cancellationToken)
    {
        var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        var files = Files(root).Where(file => file.Name != MarkerName).ToList();
        var onDisk = files.ToDictionary(file => file.Name, file => file.Path, StringComparer.Ordinal);
        // Where the system ignores case, a file can lie in a folder that another entry spells differently: it keeps the name of its own entry.
        var respelled = OperatingSystem.IsLinux() ? [] : files.Where(file => !manifest.Entries.ContainsKey(file.Name))
            .DistinctBy(file => file.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(file => file.Name, file => file.Name, StringComparer.OrdinalIgnoreCase);
        using var original = File.OpenRead(manifest.Apk);
        using var stream = File.Create(temp);
        var zip = new ZipRewrite(stream);
        foreach (var entry in ZipRewrite.Read(original))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var known = manifest.Entries.GetValueOrDefault(entry.Name);
            if (known is { Size: < 0 } && !Signing.IsSignature(entry.Name))
            {
                zip.Copy(original, entry, cancellationToken);
                continue;
            }

            if (Signing.IsSignature(entry.Name) || (!onDisk.Remove(entry.Name, out var path) && !(respelled.Remove(entry.Name, out var spelled) && onDisk.Remove(spelled, out path)))) continue; // the old signature, a folder entry or a deleted file
            if ((packageSuffix.Length > 0 || edits is not null) && entry.Name == AndroidManifest)
            {
                Rename(path, temp + ".xml", packageSuffix, edits);
                zip.Add(entry.Name, temp + ".xml", stored: entry.Method == 0, cancellationToken, entry);
                continue;
            }

            var file = new FileInfo(path);
            if (known is not null && known.Size == file.Length && known.Ticks == file.LastWriteTimeUtc.Ticks && known.Crc == entry.Crc) zip.Copy(original, entry, cancellationToken);
            else zip.Add(entry.Name, path, stored: entry.Method == 0, cancellationToken, entry); // what Android maps (resources.arsc, media, libraries) stays uncompressed
        }

        foreach (var (name, path) in onDisk.Where(file => !IncludedFiles.IsTemporary(file.Key)).OrderBy(file => file.Key, StringComparer.Ordinal))
            zip.Add(name, path, stored: Signing.IsUncompressedExtension(name), cancellationToken);
        zip.Finish();
    }

    // A link would put a file from elsewhere on the computer into the package.
    private static IEnumerable<(string Path, string Name)> Files(string root)
    {
        foreach (var item in new DirectoryInfo(root).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
        {
            var name = Path.GetRelativePath(root, item.FullName).Replace('\\', '/');
            if (item.LinkTarget is not null) throw new IOException(Localizer.Current.Format("apkText.entryOutside", ("entry", name)));
            if (item is FileInfo) yield return (item.FullName, name);
        }
    }

    private const string AndroidManifest = "AndroidManifest.xml";
    private static readonly Uri AndroidNamespace = new("http://schemas.android.com/apk/res/android");
    private static readonly string[] Components = ["application", "activity", "activity-alias", "service", "receiver", "provider", "instrumentation"];

    /// <summary>
    /// Gives the app the package name plus <paramref name="suffix"/>. Classes named relative to the old package are written out in full,
    /// and the provider authorities and permissions the app declares under its own name move with it, since two apps cannot share them.
    /// </summary>
    internal static void Rename(string source, string target, string suffix, ApkEdits? edits = null)
    {
        AxmlElement root;
        using (var stream = File.OpenRead(source)) root = AxmlLoader.LoadDocument(stream);
        var package = root.Attributes.Single(a => a.Name == "package" && a.Namespace is null);
        var old = (string)package.Value;
        if (edits is not null)
        {
            if (edits.Code is { } code) Set(root, "versionCode", 0x0101021b, code);
            if (edits.Version.Length > 0) Set(root, "versionName", 0x0101021c, edits.Version);
            if (edits.Label.Length > 0 && root.Children.FirstOrDefault(c => c.Name == "application") is { } app) Set(app, "label", 0x01010001, edits.Label);
        }

        static void Set(AxmlElement element, string name, int id, object value)
        {
            var field = element.Attributes.FirstOrDefault(a => a.Name == name && a.Namespace == AndroidNamespace);
            if (field is null) element.Attributes.Add(new AxmlAttribute(name, AndroidNamespace, id, value));
            else field.Value = value;
        }

        var renamed = Renamed(old, suffix, edits);
        if (renamed == old)
        {
            using var unchanged = File.Create(target);
            AxmlSaver.SaveDocument(unchanged, root);
            return;
        }
        if (suffix.Length == 0) suffix = "." + renamed;
        if (!PackageName().IsMatch(renamed))
            throw new InvalidOperationException(Localizer.Current.Format("apkText.badPackage", ("name", renamed)));
        package.Value = renamed;
        string Move(string value) => value.StartsWith(old + ".", StringComparison.Ordinal) ? renamed + value[old.Length..] : value + suffix;
        // Only the permissions this app declares move; one it uses from the system or another app keeps its name.
        var own = Walk(root).Where(e => e.Name.StartsWith("permission", StringComparison.Ordinal))
            .SelectMany(e => e.Attributes).Where(a => a.Name == "name" && a.Namespace == AndroidNamespace && a.Value is string)
            .Select(a => (string)a.Value).ToHashSet(StringComparer.Ordinal);

        foreach (var element in Walk(root))
            foreach (var attribute in element.Attributes.Where(a => a.Namespace == AndroidNamespace && a.Value is string))
            {
                var value = (string)attribute.Value;
                attribute.Value = attribute.Name switch
                {
                    "name" or "targetActivity" or "backupAgent" or "parentActivityName" or "manageSpaceActivity" or "appComponentFactory" when Components.Contains(element.Name) =>
                        value.StartsWith('.') ? old + value : value.Contains('.', StringComparison.Ordinal) ? value : old + "." + value,
                    "name" or "permission" or "readPermission" or "writePermission" when own.Contains(value) => Move(value),
                    // Two installed apps can never share an authority, so every one gets a new name.
                    "authorities" => string.Join(';', value.Split(';').Select(Move)),
                    _ => value,
                };
            }

        using var output = File.Create(target);
        AxmlSaver.SaveDocument(output, root);

        static IEnumerable<AxmlElement> Walk(AxmlElement element) => element.Children.SelectMany(Walk).Prepend(element);
    }

    private static string Renamed(string old, string suffix, ApkEdits? edits) => (edits is { Package.Length: > 0 } ? edits.Package : old) + suffix;

    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z][A-Za-z0-9_]*)+$")]
    private static partial System.Text.RegularExpressions.Regex PackageName();

    // The folder may come from a download, marker and all: only the package it is named after, right beside it, is ever read and signed.
    private static Manifest? Read(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var marker = Path.Combine(folder, MarkerName);
        if (!File.Exists(marker)) return null;
        try
        {
            if (JsonSerializer.Deserialize<Manifest>(File.ReadAllText(marker)) is not { Apk: { } name, Entries: not null } manifest) return null;
            var apk = Path.Join(Path.GetDirectoryName(folder), Path.GetFileName(name));
            return IsApk(apk) && (FolderFor(apk).Equals(folder, PathCase) || OwnFolderFor(apk).Equals(folder, PathCase)) ? manifest with { Apk = apk } : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
