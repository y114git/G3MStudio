using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using G3MLib.Packages;
using G3MStudio.Core.Localization;
using Signing = G3MLib.Packages.ApkPackage;

namespace G3MStudio.Core.Packages;

public static partial class ApkPackage
{
    /// <summary>
    /// The apks of a split package, extracted into <paramref name="folder"/> under new names for installing them together. The stand-alone builds of a
    /// bundletool package are not parts of it unless it holds nothing else. <c>Obb</c>: the package also holds expansion files, which an install of apks
    /// leaves out. <c>Unsure</c>: some parts name no version code, so a device may refuse the set.
    /// </summary>
    /// <exception cref="InvalidDataException">The apks are no single set (several variants, apps or versions): a device would refuse them.</exception>
    public static (IReadOnlyList<string> Apks, bool Obb, bool Unsure) ExtractParts(string package, string folder)
    {
        using var archive = ZipFile.OpenRead(package);
        var apks = new List<string>();
        var names = new List<(string? Package, string? Split, int? Code)>();
        var complete = false;
        try
        {
            foreach (var entry in Parts(archive))
            {
                var target = Path.Join(folder, $"{Guid.NewGuid():N}.apk");
                apks.Add(target);
                entry.ExtractToFile(target);
                using var apk = ZipFile.OpenRead(target);
                using var manifest = apk.GetEntry(AndroidManifest)?.Open() ?? throw new InvalidDataException(Localizer.Current["apk.partsUnclear"]);
                names.Add(ManifestNames(manifest));
            }

            // One app in one version, one base and every split once.
            if (names.Count(n => n.Split is null) != 1 || names.Any(n => n.Package is null || n.Package != names[0].Package) ||
                names.Select(n => n.Code).OfType<int>().Distinct().Skip(1).Any() || names.DistinctBy(n => n.Split).Count() != names.Count)
                throw new InvalidDataException(Localizer.Current["apk.partsUnclear"]);
            complete = true;
            return (apks, archive.Entries.Any(e => e.FullName.EndsWith(".obb", StringComparison.OrdinalIgnoreCase)),
                names.Any(n => n.Code is null) && names.Any(n => n.Code is not null));
        }
        finally
        {
            if (!complete)
                foreach (var apk in apks) File.Delete(apk);
        }
    }

    // The splits; a package of stand-alone builds only has its one build as its part.
    private static List<ZipArchiveEntry> Parts(ZipArchive archive)
    {
        var apks = archive.Entries.Where(e => e.FullName.EndsWith(".apk", StringComparison.OrdinalIgnoreCase)).ToList();
        var splits = apks.Where(e => !e.FullName.StartsWith("standalones/", StringComparison.Ordinal)).ToList();
        return splits.Count > 0 ? splits : apks.Count == 1 ? apks : [];
    }

    // The package name before and after, when the edits reach what an installer reads beside the parts.
    private static async Task<(string Old, string New)?> PackageNamesAsync(ZipArchive archive, string game, string temp, (string Suffix, ApkEdits? Edits) changes, CancellationToken token)
    {
        if (changes is { Suffix.Length: 0, Edits: null }) return null;
        var entry = archive.GetEntry(game) ?? throw new InvalidDataException(Localizer.Current["apk.noData"]);
        await entry.ExtractToFileAsync(temp, overwrite: true, token);
        await using var apk = await ZipFile.OpenReadAsync(temp, token);
        if (apk.GetEntry(AndroidManifest) is not { } manifest) return null;
        await using var content = await manifest.OpenAsync(token);
        return ManifestNames(content).Package is { } old ? (old, Renamed(old, changes.Suffix, changes.Edits)) : null;
    }

    // An expansion file carries the app's name and version code: main.3.com.game.obb in Android/obb/com.game. An install_path can name the folder alone,
    // so whole folder names and a whole file name are renamed, each on its own.
    private static string ObbName(string path, (string Old, string New) names, ApkEdits? edits)
    {
        var parts = path.Split('/');
        for (var i = 1; i < parts.Length; i++)
            if (parts[i - 1] == "obb" && parts[i] == names.Old) parts[i] = names.New;
        var match = Regex.Match(parts[^1], $@"^(main|patch)\.(\d+)\.{Regex.Escape(names.Old)}\.obb$", RegexOptions.None, TimeSpan.FromSeconds(1));
        if (match.Success) parts[^1] = $"{match.Groups[1].Value}.{edits?.Code?.ToString(CultureInfo.InvariantCulture) ?? match.Groups[2].Value}.{names.New}.obb";
        return string.Join('/', parts);
    }

    // manifest.json of an xapk and info.json of an apkm. Fields this does not know stay as they are.
    private static string Describe(string json, (string Old, string New) names, ApkEdits? edits)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(json); }
        catch (JsonException) { return json; }
        if (root is not JsonObject info) return json;
        Set("package_name", names.New);
        Set("pname", names.New);
        if (edits?.Code is { } code)
        {
            var number = code.ToString(CultureInfo.InvariantCulture);
            Set("version_code", number);
            Set("versioncode", number);
        }

        if (edits is { Version.Length: > 0 })
        {
            Set("version_name", edits.Version);
            Set("release_version", edits.Version);
        }

        if (info["expansions"] is JsonArray expansions)
            foreach (var expansion in expansions.OfType<JsonObject>())
                foreach (var key in new[] { "file", "install_path" })
                    if (expansion[key] is JsonValue value && value.TryGetValue(out string? path))
                        expansion[key] = ObbName(path, names, edits);
        return info.ToJsonString();

        // A field that was a number stays one.
        void Set(string field, string value)
        {
            if (info[field] is not { } now) return;
            info[field] = now.GetValueKind() == JsonValueKind.Number && long.TryParse(value, CultureInfo.InvariantCulture, out var number) ? JsonValue.Create(number) : JsonValue.Create(value);
        }
    }

    private static bool Split(string path) => Path.GetExtension(path).ToLowerInvariant() is ".xapk" or ".apks" or ".apkm";

    private static string ExtractGame(string package, string target, CancellationToken token)
    {
        using var archive = ZipFile.OpenRead(package);
        foreach (var part in Parts(archive))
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
            var names = await PackageNamesAsync(archive, manifest.Part ?? "", part, changes, token);
            var found = false;
            foreach (var entry in ZipRewrite.Read(original))
            {
                token.ThrowIfCancellationRequested();
                if (!entry.Name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
                {
                    var name = names is { } n ? ObbName(entry.Name, n, edits) : entry.Name;
                    var listing = names is not null && entry.Name is "manifest.json" or "info.json";
                    if (name == entry.Name && !listing)
                    {
                        output.Copy(original, entry, token);
                        continue;
                    }

                    var kept = archive.GetEntry(entry.Name) ?? throw new InvalidDataException(Localizer.Current["apkText.directoryDamaged"]);
                    await kept.ExtractToFileAsync(part, overwrite: true, token);
                    if (listing) await File.WriteAllTextAsync(part, Describe(await File.ReadAllTextAsync(part, token), names.GetValueOrDefault(), edits), token);
                    // A replaced entry hands on its stored name too, so a renamed one gets none.
                    output.Add(name, part, entry.Method == 0, token, name == entry.Name ? entry : null);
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
