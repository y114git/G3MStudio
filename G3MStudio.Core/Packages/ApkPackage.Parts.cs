using System.IO.Compression;
using G3MLib.Packages;
using G3MStudio.Core.Localization;
using Signing = G3MLib.Packages.ApkPackage;

namespace G3MStudio.Core.Packages;

public static partial class ApkPackage
{
    /// <summary>
    /// The apks of a split package, extracted into <paramref name="folder"/> under new names for installing them together. The stand-alone builds of a
    /// bundletool package are not parts of it. <c>Obb</c>: the package also holds expansion files, which an install of apks leaves out.
    /// </summary>
    /// <exception cref="InvalidDataException">The apks are no single set (several variants, several apps): a device would refuse them.</exception>
    public static (IReadOnlyList<string> Apks, bool Obb) ExtractParts(string package, string folder)
    {
        using var archive = ZipFile.OpenRead(package);
        var apks = new List<string>();
        var names = new List<(string? Package, string? Split)>();
        foreach (var entry in archive.Entries.Where(e => IsPart(e.FullName)))
        {
            var target = Path.Join(folder, $"{Guid.NewGuid():N}.apk");
            entry.ExtractToFile(target);
            apks.Add(target);
            using var apk = ZipFile.OpenRead(target);
            using var manifest = apk.GetEntry(AndroidManifest)?.Open() ?? throw new InvalidDataException(Localizer.Current["apk.partsUnclear"]);
            names.Add(ManifestNames(manifest));
        }

        // One app, one base and every split once.
        if (names.Count(n => n.Split is null) != 1 || names.Any(n => n.Package != names[0].Package) || names.DistinctBy(n => n.Split).Count() != names.Count)
            throw new InvalidDataException(Localizer.Current["apk.partsUnclear"]);
        return (apks, archive.Entries.Any(e => e.FullName.EndsWith(".obb", StringComparison.OrdinalIgnoreCase)));
    }

    private static bool IsPart(string entry) => entry.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) && !entry.StartsWith("standalones/", StringComparison.Ordinal);

    private static bool Split(string path) => Path.GetExtension(path).ToLowerInvariant() is ".xapk" or ".apks" or ".apkm";

    private static string ExtractGame(string package, string target, CancellationToken token)
    {
        using var archive = ZipFile.OpenRead(package);
        foreach (var part in archive.Entries.Where(e => IsPart(e.FullName)))
        {
            token.ThrowIfCancellationRequested();
            part.ExtractToFile(target, overwrite: true);
            using var apk = ZipFile.OpenRead(target);
            if (apk.Entries.Any(e => IsGameData(e.FullName))) return part.FullName;
        }

        throw new InvalidDataException(Localizer.Current["apk.noData"]);
    }

    private static async Task BuildPartsAsync(string folder, Manifest manifest, string temp, string key, (string Suffix, ApkEdits? Edits) changes, CancellationToken token)
    {
        var (suffix, edits) = changes;
        await using var archive = await ZipFile.OpenReadAsync(manifest.Apk, token);
        using var original = File.OpenRead(manifest.Apk);
        await using var stream = File.Create(temp);
        var output = new ZipRewrite(stream, alignStored: false);
        var part = temp + ".apk";
        var signed = part + ".signed";
        try
        {
            var found = false;
            foreach (var entry in ZipRewrite.Read(original))
            {
                token.ThrowIfCancellationRequested();
                if (!entry.Name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
                {
                    output.Copy(original, entry, token);
                    continue;
                }

                var source = archive.GetEntry(entry.Name) ?? throw new InvalidDataException(Localizer.Current["apkText.directoryDamaged"]);
                await source.ExtractToFileAsync(part, overwrite: true, token);
                if (entry.Name == manifest.Part)
                {
                    found = true;
                    WriteUnsigned(folder, manifest with { Apk = part }, signed, suffix, edits, token);
                }
                else
                {
                    using var input = File.OpenRead(part);
                    using var file = File.Create(signed);
                    var zip = new ZipRewrite(file);
                    foreach (var item in ZipRewrite.Read(input))
                    {
                        if (Signing.IsSignature(item.Name)) continue;
                        if (item.Name == AndroidManifest && (suffix.Length > 0 || edits is not null))
                        {
                            await using var apk = await ZipFile.OpenReadAsync(part, token);
                            var xml = apk.GetEntry(AndroidManifest) ?? throw new InvalidDataException(Localizer.Current["apkText.directoryDamaged"]);
                            await xml.ExtractToFileAsync(part + ".xml", overwrite: true, token);
                            Rename(part + ".xml", temp + ".xml", suffix, edits);
                            zip.Add(item.Name, temp + ".xml", item.Method == 0, token, item);
                        }
                        else zip.Copy(input, item, token);
                    }
                    zip.Finish();
                }

                await Signing.SignAsync(signed, key, token);
                output.Add(entry.Name, signed, entry.Method == 0, token, entry);
            }
            if (!found) throw new InvalidDataException(Localizer.Current["apk.noData"]);
            output.Finish();
        }
        finally
        {
            File.Delete(part);
            File.Delete(signed);
            File.Delete(signed + ".xml");
            File.Delete(part + ".xml");
        }
    }
}
