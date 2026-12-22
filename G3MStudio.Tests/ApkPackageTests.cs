using System.IO.Compression;
using G3MStudio.Core.Packages;

namespace G3MStudio.Tests;

public sealed class ApkPackageTests
{
    [Fact]
    public async Task AModdedPackageCarriesTheEditsOfTheFolderAndANewSignature()
    {
        using var dir = new TempDir();
        var folder = UnpackAndEdit(dir.File("game.apk"));

        var output = await ApkPackage.BuildAsync(folder, ApkPackage.SigningPem(dir.File("key.pem")), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(dir.File("game-modded.apk"), output);
        CheckBuilt(output, dir.File("game.apk"));
    }

    [Fact]
    public void PackageFilesIncludeOtherFoldersButKeepTheDataAndBuildMetadataOutOfReach()
    {
        using var dir = new TempDir();
        var folder = UnpackAndEdit(dir.File("game.apk"));
        var assets = new Core.Workspace.IncludedFiles(ApkPackage.DataFile(folder)!);
        var package = Assert.IsType<Core.Workspace.IncludedFiles>(assets.PackageFiles());
        Assert.Equal(folder, package.Root);
        var files = package.Scan().Files.Select(f => f.Path).ToList();
        Assert.Contains("lib/arm64-v8a/libgame.so", files);
        Assert.Contains("assets/new.txt", files);
        Assert.DoesNotContain("assets/game.droid", files);
        Assert.DoesNotContain(ApkPackage.MarkerName, files);
        Assert.Throws<InvalidOperationException>(() => package.Resolve(ApkPackage.MarkerName));
        Assert.Throws<InvalidOperationException>(() => package.Resolve("assets/game.droid"));
        Assert.Throws<InvalidOperationException>(() => package.Resolve("../game.apk"));
        Assert.Null(package.PackageFiles());
    }

    [Fact]
    public async Task ASeparateBuildDoesNotAskToUninstallTheOriginal()
    {
        using var dir = new TempDir();
        var apk = dir.File("game.apk");
        var token = TestContext.Current.CancellationToken;
        await using (var zip = await ZipFile.OpenAsync(apk, ZipArchiveMode.Create, token))
        {
            var manifest = new QuestPatcher.Axml.AxmlElement("manifest");
            manifest.Attributes.Add(new QuestPatcher.Axml.AxmlAttribute("package", null, null, "com.game"));
            using var buffer = new MemoryStream();
            QuestPatcher.Axml.AxmlSaver.SaveDocument(buffer, manifest);
            await using var stream = await zip.CreateEntry("AndroidManifest.xml").OpenAsync(token);
            await stream.WriteAsync(buffer.ToArray(), token);
        }

        var folder = ApkPackage.Unpack(apk, cancellationToken: token);
        await HeadlessApp.Run(async () =>
        {
            var window = TabsWorkspaceTests.NewWindow(dir);
            try
            {
                window.Workspaces.Settings.Update(s => s with { ApkPackageSuffix = ".mod" });
                Assert.True(await window.BuildApkAsync(folder, TestContext.Current.CancellationToken));
                var message = Localization.Loc.Current.Format("apk.builtAlongside", ("name", "game-modded.apk"));
                Assert.Contains(window.Notifications.History, n => n.Text == message);
                window.Workspaces.Settings.Update(s => s with { ApkPackageSuffix = ".1x" });
                Assert.False(await window.BuildApkAsync(folder, TestContext.Current.CancellationToken));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void AnOwnKeyIsReadFromAKeystoreAJavaKeystoreOrAPemFile()
    {
        using var dir = new TempDir();
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        using var certificate = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=Mine", rsa, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        File.WriteAllBytes(dir.File("mine.p12"), certificate.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pkcs12, "pw"));
        File.WriteAllText(dir.File("mine.pem"), certificate.ExportCertificatePem() + "\n" + rsa.ExportEncryptedPkcs8PrivateKeyPem("pw",
            new System.Security.Cryptography.PbeParameters(System.Security.Cryptography.PbeEncryptionAlgorithm.Aes256Cbc, System.Security.Cryptography.HashAlgorithmName.SHA256, 1000)));
        var jks = new Org.BouncyCastle.Security.JksStore();
        jks.SetKeyEntry("mine", Org.BouncyCastle.Security.PrivateKeyFactory.CreateKey(rsa.ExportPkcs8PrivateKey()), "pw".ToCharArray(), [new Org.BouncyCastle.X509.X509Certificate(certificate.RawData)]);
        using (var stream = File.Create(dir.File("mine.jks"))) jks.Save(stream, "pw".ToCharArray());

        foreach (var file in new[] { "mine.p12", "mine.jks", "mine.pem" })
        {
            var pem = ApkPackage.KeyPem(dir.File(file), "pw");
            using var loaded = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(pem, pem);
            Assert.Equal(certificate.Thumbprint, loaded.Thumbprint);
            Assert.True(loaded.HasPrivateKey, file);
        }

        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => ApkPackage.KeyPem(dir.File("mine.p12"), "wrong"));
    }

    private static string UnpackAndEdit(string apk)
    {
        using (var zip = ZipFile.Open(apk, ZipArchiveMode.Create))
        {
            Add(zip, "assets/game.droid", "data", CompressionLevel.NoCompression);
            Add(zip, "assets/gone.txt", "gone", CompressionLevel.Optimal);
            Add(zip, "classes.dex", "dex", CompressionLevel.Optimal);
            Add(zip, "lib/arm64-v8a/libgame.so", "native", CompressionLevel.NoCompression);
            Add(zip, "assets/big.bin", new string('x', 100_000), CompressionLevel.NoCompression);
            Add(zip, "META-INF/CERT.RSA", "old signature", CompressionLevel.Optimal);
        }

        var folder = ApkPackage.Unpack(apk);
        var data = ApkPackage.DataFile(folder);
        Assert.Equal(Path.Combine(folder, "assets", "game.droid"), data);
        Assert.Equal(folder, ApkPackage.FolderOf(data!));
        File.WriteAllText(data!, "edited");
        File.WriteAllText(Path.Combine(folder, "assets", "big.bin"), "small now");
        File.Delete(Path.Combine(folder, "assets", "gone.txt"));
        File.WriteAllText(Path.Combine(folder, "assets", "new.txt"), "new");
        return folder;
    }

    private static void CheckBuilt(string output, string apk)
    {
        using var built = ZipFile.OpenRead(output);
        Assert.Equal("edited", Read(built, "assets/game.droid"));
        Assert.Equal(built.GetEntry("assets/game.droid")!.Length, built.GetEntry("assets/game.droid")!.CompressedLength); // stays uncompressed
        Assert.Equal("new", Read(built, "assets/new.txt"));
        Assert.Equal("dex", Read(built, "classes.dex"));
        Assert.Null(built.GetEntry("assets/gone.txt"));
        Assert.Null(built.GetEntry("META-INF/CERT.RSA"));
        Assert.Contains(built.Entries, e => e.FullName.StartsWith("META-INF/", StringComparison.Ordinal) && e.FullName.EndsWith(".RSA", StringComparison.Ordinal));
        Assert.Equal("native", Read(built, "lib/arm64-v8a/libgame.so"));
        Assert.Equal(0, DataOffset(output, "lib/arm64-v8a/libgame.so") % 16384); // Android maps native libraries by page
        Assert.Equal(0, DataOffset(output, "assets/game.droid") % 4);
        Assert.True(new FileInfo(output).Length < 20_000 + 16384, "the replaced 100 KB file left no dead space behind");
        using var original = ZipFile.OpenRead(apk);
        Assert.Equal("data", Read(original, "assets/game.droid")); // the original stays as it was
    }

    [Fact]
    public void ASuffixRenamesTheAppWithItsRelativeClassesProvidersAndOwnPermissions()
    {
        using var dir = new TempDir();
        var android = new Uri("http://schemas.android.com/apk/res/android");
        QuestPatcher.Axml.AxmlElement Element(string name, params (string Name, string Value)[] attributes)
        {
            var element = new QuestPatcher.Axml.AxmlElement(name);
            foreach (var (key, value) in attributes) element.Attributes.Add(new QuestPatcher.Axml.AxmlAttribute(key, android, null, value));
            return element;
        }

        var root = new QuestPatcher.Axml.AxmlElement("manifest");
        root.DeclaredNamespaces["android"] = android;
        root.Attributes.Add(new QuestPatcher.Axml.AxmlAttribute("package", null, null, "com.game"));
        var application = Element("application", ("name", "App"));
        application.Children.Add(Element("activity", ("name", ".Main")));
        application.Children.Add(Element("activity", ("name", "com.yoyogames.runner.RunnerActivity")));
        application.Children.Add(Element("provider", ("name", "androidx.core.content.FileProvider"), ("authorities", "com.game.files;other.thing"), ("permission", "com.game.permission.READ")));
        root.Children.Add(Element("permission", ("name", "com.game.permission.READ")));
        root.Children.Add(Element("uses-permission", ("name", "android.permission.INTERNET")));
        root.Children.Add(Element("uses-permission", ("name", "com.game.permission.ELSEWHERE")));
        application.Children.Add(Element("activity", ("name", ".Settings"), ("parentActivityName", ".Main")));
        root.Children.Add(application);
        using (var stream = File.Create(dir.File("in.xml"))) QuestPatcher.Axml.AxmlSaver.SaveDocument(stream, root);

        ApkPackage.Rename(dir.File("in.xml"), dir.File("out.xml"), ".mod");

        using var read = File.OpenRead(dir.File("out.xml"));
        var values = Flatten(QuestPatcher.Axml.AxmlLoader.LoadDocument(read)).Order(StringComparer.Ordinal);
        Assert.Equal(
            ["android.permission.INTERNET", "androidx.core.content.FileProvider", "com.game.App", "com.game.Main", "com.game.Main", "com.game.Settings", "com.game.mod",
             "com.game.mod.files;other.thing.mod", "com.game.mod.permission.READ", "com.game.mod.permission.READ", "com.game.permission.ELSEWHERE", "com.yoyogames.runner.RunnerActivity"],
            values);
        Assert.Throws<InvalidOperationException>(() => ApkPackage.Rename(dir.File("in.xml"), dir.File("bad.xml"), ".1x"));
    }

    [Fact]
    public void AnEntryThatPointsOutsideThePackageIsRefused()
    {
        using var dir = new TempDir();
        var apk = dir.File("evil.apk");
        using (var zip = ZipFile.Open(apk, ZipArchiveMode.Create)) Add(zip, "../escape.txt", "x", CompressionLevel.Optimal);
        Assert.Throws<InvalidDataException>(() => ApkPackage.Unpack(apk, cancellationToken: TestContext.Current.CancellationToken));
        Assert.False(File.Exists(dir.File("escape.txt")));
    }

    [Fact]
    public void AFolderStudioDidNotMakeIsLeftAlone()
    {
        using var dir = new TempDir();
        var apk = dir.File("game.apk");
        using (var zip = ZipFile.Open(apk, ZipArchiveMode.Create)) Add(zip, "assets/game.droid", "data", CompressionLevel.Optimal);
        Directory.CreateDirectory(dir.File("game_apk"));
        File.WriteAllText(Path.Combine(dir.File("game_apk"), "mine.txt"), "mine");
        Assert.Throws<IOException>(() => ApkPackage.Unpack(apk, cancellationToken: TestContext.Current.CancellationToken));
        Assert.False(File.Exists(Path.Combine(dir.File("game_apk"), "assets", "game.droid")));
    }

    private static IEnumerable<string> Flatten(QuestPatcher.Axml.AxmlElement element) =>
        element.Attributes.Select(a => a.Value).OfType<string>().Concat(element.Children.SelectMany(Flatten));

    private static long DataOffset(string apk, string name)
    {
        using var file = File.OpenRead(apk);
        var entry = ZipRewrite.Read(file).Single(e => e.Name == name);
        var header = new byte[30];
        file.Seek(entry.HeaderOffset, SeekOrigin.Begin);
        file.ReadExactly(header);
        return entry.HeaderOffset + 30 + BitConverter.ToUInt16(header, 26) + BitConverter.ToUInt16(header, 28);
    }

    private static void Add(ZipArchive zip, string name, string text, CompressionLevel level)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name, level).Open());
        writer.Write(text);
    }

    private static string Read(ZipArchive zip, string name)
    {
        using var reader = new StreamReader(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }
}
