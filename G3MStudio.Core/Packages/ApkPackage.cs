using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using G3MStudio.Core.Localization;
using G3MStudio.Core.Workspace;
using QuestPatcher.Axml;
using QuestPatcher.Zip;

namespace G3MStudio.Core.Packages;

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
    private sealed record Manifest(string Apk, Dictionary<string, Entry> Entries, string? Contents = null);

    public static bool IsApk(string path) => path.EndsWith(".apk", StringComparison.OrdinalIgnoreCase);

    public static string FolderFor(string apk) => Path.Join(Path.GetDirectoryName(Path.GetFullPath(apk)), Path.GetFileNameWithoutExtension(apk) + "_apk");

    public static string OutputFor(string apk) => Path.Join(Path.GetDirectoryName(Path.GetFullPath(apk)), Path.GetFileNameWithoutExtension(apk) + "-modded.apk");

    /// <summary>The unpacked folder a file lies in, or null when it is not inside one.</summary>
    public static string? FolderOf(string path)
    {
        for (var dir = Path.GetDirectoryName(Path.GetFullPath(path)); dir is not null; dir = Path.GetDirectoryName(dir))
            if (Read(dir) is not null) return dir;
        return null;
    }

    /// <summary>The GameMaker data file of an unpacked folder: assets/game.droid in an Android build.</summary>
    public static string? DataFile(string folder)
    {
        var assets = Path.Combine(folder, "assets");
        if (!Directory.Exists(assets)) return null;
        var main = Path.Combine(assets, "game.droid");
        return File.Exists(main) ? main : Directory.EnumerateFiles(assets, "*.droid").Concat(Directory.EnumerateFiles(assets, "data.win")).FirstOrDefault();
    }

    /// <summary>Unpacks the package, or keeps the folder of an earlier unpack of it so its edits stay.</summary>
    public static string Unpack(string apk, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        apk = Path.GetFullPath(apk);
        var folder = FolderFor(apk);
        if (Read(folder) is { } earlier)
        {
            CheckContents(earlier, folder);
            return folder;
        }

        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) throw new IOException(Localizer.Current.Format("apkText.folderExists", ("folder", folder)));
        try
        {
            var entries = Extract(apk, Directory.CreateDirectory(folder).FullName + Path.DirectorySeparatorChar, progress, cancellationToken);
            File.WriteAllText(Path.Combine(folder, MarkerName), JsonSerializer.Serialize(new Manifest(Path.GetFileName(apk), entries, ContentsOf(apk))));
            return folder;
        }
        catch
        {
            Directory.Delete(folder, recursive: true); // it was new or empty, and half a package left here would stop the next try
            throw;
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
            if (entry.FullName.EndsWith('/') || IsSignature(entry.FullName) || entry.Name.Equals(MarkerName, StringComparison.OrdinalIgnoreCase)) continue;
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
    /// Writes the modded package and returns its path. <paramref name="certificatePem"/> holds the certificate and its RSA key.
    /// A <paramref name="packageSuffix"/> such as ".mod" renames the app, so it installs beside the original instead of updating it.
    /// </summary>
    public static async Task<string> BuildAsync(string folder, string certificatePem, string packageSuffix = "", CancellationToken cancellationToken = default)
    {
        var manifest = Read(folder) ?? throw new InvalidOperationException(Localizer.Current.Format("apkText.notUnpacked", ("folder", folder)));
        CheckContents(manifest, folder);
        var output = OutputFor(manifest.Apk);
        var temp = $"{output}.{Guid.NewGuid():N}.tmp";
        try
        {
            WriteUnsigned(folder, manifest, temp, packageSuffix, cancellationToken);
            await using (var stream = File.Open(temp, FileMode.Open, FileAccess.ReadWrite))
            {
                var apk = await ApkZip.OpenAsync(stream, cancellationToken);
                apk.CertificatePem = certificatePem;
                await apk.DisposeAsync();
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
    private static void WriteUnsigned(string folder, Manifest manifest, string temp, string packageSuffix, CancellationToken cancellationToken)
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
            if (known is { Size: < 0 } && !IsSignature(entry.Name))
            {
                zip.Copy(original, entry);
                continue;
            }

            if (IsSignature(entry.Name) || (!onDisk.Remove(entry.Name, out var path) && !(respelled.Remove(entry.Name, out var spelled) && onDisk.Remove(spelled, out path)))) continue; // the old signature, a folder entry or a deleted file
            if (packageSuffix.Length > 0 && entry.Name == AndroidManifest)
            {
                Rename(path, temp + ".xml", packageSuffix);
                zip.Add(entry.Name, temp + ".xml", stored: entry.Method == 0);
                continue;
            }

            var file = new FileInfo(path);
            if (known is not null && known.Size == file.Length && known.Ticks == file.LastWriteTimeUtc.Ticks && known.Crc == entry.Crc) zip.Copy(original, entry);
            else zip.Add(entry.Name, path, stored: entry.Method == 0); // what Android maps (resources.arsc, media, libraries) stays uncompressed
        }

        foreach (var (name, path) in onDisk.Where(file => !IncludedFiles.IsTemporary(file.Key)).OrderBy(file => file.Key, StringComparer.Ordinal))
            zip.Add(name, path, stored: Uncompressed.Contains(Path.GetExtension(name)));
        zip.Finish();
    }

    // What the Android build tools leave uncompressed: the system maps these files or plays them straight from the package.
    private static readonly HashSet<string> Uncompressed = new(StringComparer.OrdinalIgnoreCase)
    {
        ".so", ".arsc", ".ogg", ".mp3", ".wav", ".m4a", ".aac", ".mid", ".midi", ".amr", ".wma", ".mp4", ".m4v", ".webm", ".mkv", ".3gp", ".png", ".jpg", ".jpeg", ".gif",
    };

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
    internal static void Rename(string source, string target, string suffix)
    {
        AxmlElement root;
        using (var stream = File.OpenRead(source)) root = AxmlLoader.LoadDocument(stream);
        var package = root.Attributes.Single(a => a.Name == "package" && a.Namespace is null);
        var old = (string)package.Value;
        var renamed = old + suffix;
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

    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z][A-Za-z0-9_]*)+$")]
    private static partial System.Text.RegularExpressions.Regex PackageName();

    /// <summary>The certificate Studio signs packages with, made once and kept in <paramref name="file"/> so a modded game installs over the last one.</summary>
    public static string SigningPem(string file)
    {
        if (File.Exists(file)) return File.ReadAllText(file);
        using var rsa = RSA.Create(3072);
        using var certificate = SelfSigned(rsa);
        var pem = Pem(certificate, rsa);
        new FileInfo(file).Directory?.Create();
        WritePrivate(file, System.Text.Encoding.ASCII.GetBytes(pem));
        return pem;
    }

    private static X509Certificate2 SelfSigned(RSA rsa) => new CertificateRequest("CN=G3MStudio", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
        .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(30));

    // A private key: owner-only where the system has modes; on Windows the per-user profile folder already keeps others out.
    // The file takes its place only when it is whole, so a failed write leaves an earlier key as it was.
    private static void WritePrivate(string file, byte[] bytes)
    {
        var temp = $"{file}.{Guid.NewGuid():N}.tmp";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            using (var stream = new FileStream(temp, options)) stream.Write(bytes);
            File.Move(temp, file, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>
    /// The user's own signing key, so a build can update an app signed with it: a PKCS#12 keystore (.p12, .pfx, or keytool's default .jks/.keystore since Java 9),
    /// an older JKS keystore, or a PEM file with the certificate and the private key (encrypted when a password is given).
    /// The key named <paramref name="alias"/> is used, or the first one when it is empty. <paramref name="keyPassword"/> is for a JKS key with a password of its own.
    /// </summary>
    /// <exception cref="KeyPasswordException">The key does not open with the password of its keystore.</exception>
    public static string KeyPem(string file, string? password, string alias = "", string? keyPassword = null)
    {
        if (Path.GetExtension(file).Equals(".pem", StringComparison.OrdinalIgnoreCase))
        {
            using var fromPem = string.IsNullOrEmpty(password) ? X509Certificate2.CreateFromPemFile(file) : X509Certificate2.CreateFromEncryptedPemFile(file, password);
            return Pem(fromPem);
        }

        var store = new Org.BouncyCastle.Security.JksStore();
        bool jks;
        using (var probe = File.OpenRead(file)) jks = store.Probe(probe); // the probe closes the stream it reads
        if (jks)
        {
            using (var stream = File.OpenRead(file)) store.Load(stream, (password ?? "").ToCharArray());
            var name = Pick(store.Aliases.Where(store.IsKeyEntry), alias);
            try
            {
                return Pem(store.GetKey(name, (keyPassword ?? password ?? "").ToCharArray()), store.GetCertificate(name));
            }
            catch (IOException e) when (keyPassword is null)
            {
                throw new KeyPasswordException(name, e);
            }
        }

        if (alias.Length > 0)
        {
            var named = new Org.BouncyCastle.Pkcs.Pkcs12StoreBuilder().Build();
            using (var stream = File.OpenRead(file)) named.Load(stream, (password ?? "").ToCharArray());
            var name = Pick(named.Aliases.Where(named.IsKeyEntry), alias);
            return Pem(named.GetKey(name).Key, named.GetCertificate(name).Certificate);
        }

        using var fromStore = X509CertificateLoader.LoadPkcs12FromFile(file, password, X509KeyStorageFlags.Exportable);
        return Pem(fromStore);
    }

    /// <summary>Makes a signing key of the user's own: a PKCS#12 keystore, which Android Studio, keytool and apksigner read as well. An existing file is replaced.</summary>
    public static void CreateKey(string file, string password)
    {
        using var rsa = RSA.Create(3072);
        using var certificate = SelfSigned(rsa);
        var store = new Org.BouncyCastle.Pkcs.Pkcs12StoreBuilder().Build();
        store.SetKeyEntry("key0", new Org.BouncyCastle.Pkcs.AsymmetricKeyEntry(Org.BouncyCastle.Security.PrivateKeyFactory.CreateKey(rsa.ExportPkcs8PrivateKey())),
            [new Org.BouncyCastle.Pkcs.X509CertificateEntry(new Org.BouncyCastle.X509.X509Certificate(certificate.RawData))]);
        using var bytes = new MemoryStream();
        store.Save(bytes, password.ToCharArray(), new Org.BouncyCastle.Security.SecureRandom());
        WritePrivate(file, bytes.ToArray());
    }

    private static string Pick(IEnumerable<string> keys, string alias)
    {
        var names = keys.ToList();
        if (names.Count == 0) throw new CryptographicException(Localizer.Current["apkText.noPrivateKey"]);
        return alias.Length == 0 ? names[0] : names.Find(n => n.Equals(alias, StringComparison.OrdinalIgnoreCase))
            ?? throw new CryptographicException(Localizer.Current.Format("apkText.noAlias", ("name", alias), ("names", string.Join(", ", names))));
    }

    private static string Pem(Org.BouncyCastle.Crypto.AsymmetricKeyParameter key, Org.BouncyCastle.X509.X509Certificate certificate)
    {
        if (key is not Org.BouncyCastle.Crypto.Parameters.RsaKeyParameters) throw new CryptographicException(Localizer.Current["apkText.rsaOnly"]);
        using var loaded = X509CertificateLoader.LoadCertificate(certificate.GetEncoded());
        using var rsa = RSA.Create();
        rsa.ImportPkcs8PrivateKey(Org.BouncyCastle.Pkcs.PrivateKeyInfoFactory.CreatePrivateKeyInfo(key).GetEncoded(), out _);
        return Pem(loaded, rsa);
    }

    private static string Pem(X509Certificate2 certificate)
    {
        using var rsa = certificate.GetRSAPrivateKey() ?? throw new CryptographicException(Localizer.Current["apkText.rsaOnly"]);
        return Pem(certificate, rsa);
    }

    private static string Pem(X509Certificate2 certificate, RSA rsa) => certificate.ExportCertificatePem() + "\n" + rsa.ExportRSAPrivateKeyPem(); // the signer reads PKCS#1 keys only

    private static bool IsSignature(string name) =>
        name.StartsWith("META-INF/", StringComparison.Ordinal) && name.IndexOf('/', 9) < 0
        && (name.EndsWith(".SF", StringComparison.Ordinal) || name.EndsWith(".RSA", StringComparison.Ordinal) || name.EndsWith(".DSA", StringComparison.Ordinal)
            || name.EndsWith(".EC", StringComparison.Ordinal) || name == "META-INF/MANIFEST.MF");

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
            return IsApk(apk) && FolderFor(apk).Equals(folder, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ? manifest with { Apk = apk } : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
