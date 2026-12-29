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
    public static (IReadOnlyList<string> Apks, bool Obb) ExtractParts(string package, string folder)
    {
        using var archive = ZipFile.OpenRead(package);
        var apks = new List<string>();
        foreach (var entry in archive.Entries.Where(e => e.FullName.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) && !e.FullName.StartsWith("standalones/", StringComparison.Ordinal)))
        {
            var target = Path.Join(folder, $"{Guid.NewGuid():N}.apk");
            entry.ExtractToFile(target);
            apks.Add(target);
        }

        return (apks, archive.Entries.Any(e => e.FullName.EndsWith(".obb", StringComparison.OrdinalIgnoreCase)));
    }

    private static bool Split(string path) => Path.GetExtension(path).ToLowerInvariant() is ".xapk" or ".apks" or ".apkm";

    private static string ExtractGame(string package, string target, CancellationToken token)
    {
        using var archive = ZipFile.OpenRead(package);
        foreach (var part in archive.Entries.Where(e => e.FullName.EndsWith(".apk", StringComparison.OrdinalIgnoreCase)))
        {
            token.ThrowIfCancellationRequested();
            part.ExtractToFile(target, overwrite: true);
            using var apk = ZipFile.OpenRead(target);
            if (apk.Entries.Any(e => e.FullName.StartsWith("assets/", StringComparison.Ordinal) &&
                (e.FullName.EndsWith(".droid", StringComparison.OrdinalIgnoreCase) || e.FullName == "assets/data.win"))) return part.FullName;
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
