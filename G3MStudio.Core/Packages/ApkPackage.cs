using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using G3MStudio.Core.Localization;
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

    private sealed record Entry(long Size, long Ticks);

    private sealed record Manifest(string Apk, Dictionary<string, Entry> Entries);

    public static bool IsApk(string path) => path.EndsWith(".apk", StringComparison.OrdinalIgnoreCase);

    public static string FolderFor(string apk) => Path.Join(Path.GetDirectoryName(Path.GetFullPath(apk)), Path.GetFileNameWithoutExtension(apk) + "_apk");

    public static string OutputFor(string apk) => Path.Join(Path.GetDirectoryName(Path.GetFullPath(apk)), Path.GetFileNameWithoutExtension(apk) + "-modded.apk");

    /// <summary>The unpacked folder a file lies in, or null when it is not inside one.</summary>
    public static string? FolderOf(string path)
    {
        for (var dir = Path.GetDirectoryName(Path.GetFullPath(path)); dir is not null; dir = Path.GetDirectoryName(dir))
            if (File.Exists(Path.Combine(dir, MarkerName))) return dir;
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
        if (Read(folder) is { } earlier && string.Equals(earlier.Apk, apk, StringComparison.OrdinalIgnoreCase)) return folder;
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) throw new IOException(Localizer.Current.Format("apkText.folderExists", ("folder", folder)));
        var root = Directory.CreateDirectory(folder).FullName + Path.DirectorySeparatorChar;
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        using var zip = ZipFile.OpenRead(apk);
        var done = 0;
        foreach (var entry in zip.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.FullName.EndsWith('/') || IsSignature(entry.FullName)) continue;
            var target = Path.GetFullPath(Path.Combine(root, entry.FullName));
            // Exact comparison: on case-sensitive systems a sibling folder may differ only in case.
            if (!target.StartsWith(root, StringComparison.Ordinal)) throw new InvalidDataException(Localizer.Current.Format("apkText.entryOutside", ("entry", entry.FullName)));
            new FileInfo(target).Directory?.Create();
            entry.ExtractToFile(target, overwrite: true);
            var file = new FileInfo(target);
            entries[entry.FullName] = new Entry(file.Length, file.LastWriteTimeUtc.Ticks);
            progress?.Report(++done / (double)zip.Entries.Count);
        }

        File.WriteAllText(Path.Combine(folder, MarkerName), JsonSerializer.Serialize(new Manifest(apk, entries)));
        return folder;
    }

    /// <summary>
    /// Writes the modded package and returns its path. <paramref name="certificatePem"/> holds the certificate and its RSA key.
    /// A <paramref name="packageSuffix"/> such as ".mod" renames the app, so it installs beside the original instead of updating it.
    /// </summary>
    public static async Task<string> BuildAsync(string folder, string certificatePem, string packageSuffix = "", CancellationToken cancellationToken = default)
    {
        var manifest = Read(folder) ?? throw new InvalidOperationException(Localizer.Current.Format("apkText.notUnpacked", ("folder", folder)));
        var output = OutputFor(manifest.Apk);
        var temp = output + ".tmp";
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
        var onDisk = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(path => (Path: path, Name: Path.GetRelativePath(root, path).Replace('\\', '/')))
            .Where(file => file.Name != MarkerName)
            .ToDictionary(file => file.Name, file => file.Path, StringComparer.Ordinal);
        using var original = File.OpenRead(manifest.Apk);
        using var stream = File.Create(temp);
        var zip = new ZipRewrite(stream);
        foreach (var entry in ZipRewrite.Read(original))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsSignature(entry.Name) || !onDisk.Remove(entry.Name, out var path)) continue; // the old signature, a folder entry or a deleted file
            if (packageSuffix.Length > 0 && entry.Name == AndroidManifest)
            {
                Rename(path, temp + ".xml", packageSuffix);
                zip.Add(entry.Name, temp + ".xml", stored: entry.Method == 0);
                continue;
            }

            var file = new FileInfo(path);
            if (manifest.Entries.GetValueOrDefault(entry.Name) is { } known && known.Size == file.Length && known.Ticks == file.LastWriteTimeUtc.Ticks) zip.Copy(original, entry);
            else zip.Add(entry.Name, path, stored: entry.Method == 0); // what Android maps (resources.arsc, media, libraries) stays uncompressed
        }

        foreach (var (name, path) in onDisk.OrderBy(file => file.Key, StringComparer.Ordinal)) zip.Add(name, path, stored: false);
        zip.Finish();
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
        var request = new CertificateRequest("CN=G3MStudio", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(30));
        var pem = Pem(certificate, rsa);
        new FileInfo(file).Directory?.Create();
        // The private key: owner-only where the system has modes; on Windows the per-user profile folder already keeps others out.
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var writer = new StreamWriter(new FileStream(file, options));
        writer.Write(pem);
        return pem;
    }

    /// <summary>
    /// The user's own signing key, so a build can update an app signed with it: a PKCS#12 keystore (.p12, .pfx, or keytool's default .jks/.keystore since Java 9),
    /// an older JKS keystore, or a PEM file with the certificate and the private key (encrypted when a password is given). The first key entry is used.
    /// </summary>
    public static string KeyPem(string file, string? password)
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
            var alias = store.Aliases.FirstOrDefault(store.IsKeyEntry) ?? throw new CryptographicException(Localizer.Current["apkText.noPrivateKey"]);
            if (store.GetKey(alias, (password ?? "").ToCharArray()) is not Org.BouncyCastle.Crypto.Parameters.RsaKeyParameters key)
                throw new CryptographicException(Localizer.Current["apkText.rsaOnly"]);
            using var certificate = X509CertificateLoader.LoadCertificate(store.GetCertificate(alias).GetEncoded());
            using var rsa = RSA.Create();
            rsa.ImportPkcs8PrivateKey(Org.BouncyCastle.Pkcs.PrivateKeyInfoFactory.CreatePrivateKeyInfo(key).GetEncoded(), out _);
            return Pem(certificate, rsa);
        }

        using var fromStore = X509CertificateLoader.LoadPkcs12FromFile(file, password, X509KeyStorageFlags.Exportable);
        return Pem(fromStore);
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

    private static Manifest? Read(string folder)
    {
        var marker = Path.Combine(folder, MarkerName);
        return File.Exists(marker) ? JsonSerializer.Deserialize<Manifest>(File.ReadAllText(marker)) : null;
    }
}
