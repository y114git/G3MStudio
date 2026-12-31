using System.IO.Compression;
using G3MLib.Packages;
using ApkPackage = G3MStudio.Core.Packages.ApkPackage;
using Signing = G3MLib.Packages.ApkPackage;

namespace G3MStudio.Tests;

public sealed class ApkPackageTests
{
    [Fact]
    public async Task AModdedPackageCarriesTheEditsOfTheFolderAndANewSignature()
    {
        using var dir = new TempDir();
        var folder = UnpackAndEdit(dir.File("game.apk"));

        var output = await ApkPackage.BuildAsync(folder, Signing.SigningPem(dir.File("key.pem")), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(dir.File("game-modded.apk"), output);
        CheckBuilt(output, dir.File("game.apk"));
        var reopened = ApkPackage.Unpack(output, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(ApkPackage.SameSigner(reopened, Signing.SigningPem(dir.File("key.pem"))));
        Assert.False(ApkPackage.SameSigner(reopened, Signing.SigningPem(dir.File("other.pem"))));
    }

    [Theory]
    [InlineData(0x7109871au)]
    [InlineData(0xf05368c0u)]
    public async Task APackageSignedOnlyInTheSigningBlockIsComparedByItsCertificate(uint scheme)
    {
        using var dir = new TempDir();
        var apk = dir.File("game.apk");
        var folder = UnpackAndEdit(apk);
        var own = Signing.SigningPem(dir.File("key.pem"));
        using var certificate = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(own);

        // signer { signed data { digests, certificates } } before the central directory, and no META-INF signature files.
        static byte[] Prefixed(byte[] value) => [.. BitConverter.GetBytes(value.Length), .. value];
        var signer = Prefixed(Prefixed(Prefixed([.. Prefixed([]), .. Prefixed(Prefixed(certificate.RawData))])));
        byte[] pair = [.. BitConverter.GetBytes(signer.LongLength + 4), .. BitConverter.GetBytes(scheme), .. signer];
        var size = BitConverter.GetBytes(pair.LongLength + 24);
        byte[] block = [.. size, .. pair, .. size, .. "APK Sig Block 42"u8];
        var zip = await File.ReadAllBytesAsync(apk, TestContext.Current.CancellationToken);
        var end = zip.Length - 22;
        var directory = BitConverter.ToInt32(zip, end + 16);
        byte[] signed = [.. zip[..directory], .. block, .. zip[directory..]];
        BitConverter.GetBytes(directory + block.Length).CopyTo(signed, signed.Length - 22 + 16);
        await File.WriteAllBytesAsync(apk, signed, TestContext.Current.CancellationToken);

        Assert.True(ApkPackage.SameSigner(folder, own));
        Assert.False(ApkPackage.SameSigner(folder, Signing.SigningPem(dir.File("other.pem"))));
    }

    [Fact]
    public async Task ASplitPackageIsInstalledFromItsPartsWithoutTheStandaloneBuilds()
    {
        using var dir = new TempDir();
        var package = dir.File("game.apks");
        WritePackage(package, ("splits/base-master.apk", null), ("splits/base-arm64.apk", "config.arm64_v8a"), ("standalones/universal.apk", null));
        await using (var zip = await ZipFile.OpenAsync(package, ZipArchiveMode.Update, TestContext.Current.CancellationToken)) zip.CreateEntry("main.1.obb");

        var (apks, obb, unsure) = ApkPackage.ExtractParts(package, Directory.CreateDirectory(dir.File("parts")).FullName);

        Assert.Equal(2, apks.Count);
        Assert.All(apks, apk => Assert.True(File.Exists(apk)));
        Assert.True(obb);
        Assert.False(unsure);
    }

    [Fact]
    public void APackageWithSeveralVariantsIsNotInstalled()
    {
        using var dir = new TempDir();
        WritePackage(dir.File("game.apks"), ("splits/base-master.apk", null), ("splits/base-master_2.apk", null));

        Assert.Throws<InvalidDataException>(() => ApkPackage.ExtractParts(dir.File("game.apks"), Directory.CreateDirectory(dir.File("parts")).FullName));
    }

    [Fact]
    public async Task TheEditedPartIsOneThatGetsInstalledAndHoldsTheDataFile()
    {
        using var dir = new TempDir();
        var package = dir.File("game.apks");
        await using (var zip = await ZipFile.OpenAsync(package, ZipArchiveMode.Create, TestContext.Current.CancellationToken))
            foreach (var (name, entry) in new[] { ("standalones/universal.apk", "assets/game.droid"), ("splits/base-other.apk", "assets/deep/game.droid"), ("splits/base-master.apk", "assets/game.droid") })
            {
                var part = dir.File(Path.GetFileName(name));
                await using (var apk = await ZipFile.OpenAsync(part, ZipArchiveMode.Create, TestContext.Current.CancellationToken))
                    Add(apk, entry, name, CompressionLevel.NoCompression);
                await zip.CreateEntryFromFileAsync(part, name, TestContext.Current.CancellationToken);
            }

        var folder = ApkPackage.Unpack(package, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("splits/base-master.apk", await File.ReadAllTextAsync(ApkPackage.DataFile(folder)!, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("com.game", 8)]
    [InlineData("com.other", 7)]
    [InlineData(null, 7)]
    public void PartsOfAnotherAppOrVersionAreRefusedAndLeaveNothing(string? package, int code)
    {
        using var dir = new TempDir();
        WritePackage(dir.File("game.apks"), ("base.apk", null, "com.game", 7), ("config.apk", "config.arm64_v8a", package, code));
        var parts = Directory.CreateDirectory(dir.File("parts")).FullName;

        Assert.Throws<InvalidDataException>(() => ApkPackage.ExtractParts(dir.File("game.apks"), parts));
        Assert.Empty(Directory.GetFiles(parts));
    }

    [Fact]
    public void APartWithoutAVersionCodeInstallsWithAWarningAndALoneStandaloneIsItsOwnPart()
    {
        using var dir = new TempDir();
        WritePackage(dir.File("game.apks"), ("base.apk", null, "com.game", 7), ("config.apk", "config.arm64_v8a", "com.game", null));
        WritePackage(dir.File("none.apks"), ("base.apk", null, "com.game", null), ("config.apk", "config.arm64_v8a", "com.game", null));
        WritePackage(dir.File("alone.apks"), ("standalones/universal.apk", null, "com.game", null));
        var parts = Directory.CreateDirectory(dir.File("parts")).FullName;

        Assert.True(ApkPackage.ExtractParts(dir.File("game.apks"), parts).Unsure);
        Assert.True(ApkPackage.ExtractParts(dir.File("none.apks"), parts).Unsure);
        var (apks, _, unsure) = ApkPackage.ExtractParts(dir.File("alone.apks"), parts);
        Assert.Single(apks);
        Assert.False(unsure);
    }

    // A split package whose parts carry a manifest of com.game with the given split names.
    private static void WritePackage(string package, params (string Name, string? Split)[] parts) =>
        WritePackage(package, [.. parts.Select(part => (part.Name, part.Split, (string?)"com.game", (int?)7))]);

    private static void WritePackage(string package, params (string Name, string? Split, string? Package, int? Code)[] parts)
    {
        using var zip = ZipFile.Open(package, ZipArchiveMode.Create);
        foreach (var (name, split, app, code) in parts)
        {
            var manifest = new QuestPatcher.Axml.AxmlElement("manifest");
            if (app is not null) manifest.Attributes.Add(new QuestPatcher.Axml.AxmlAttribute("package", null, null, app));
            if (split is not null) manifest.Attributes.Add(new QuestPatcher.Axml.AxmlAttribute("split", null, null, split));
            if (code is { } number) manifest.Attributes.Add(new QuestPatcher.Axml.AxmlAttribute("versionCode", new Uri("http://schemas.android.com/apk/res/android"), 0x0101021b, number));
            using var xml = new MemoryStream();
            QuestPatcher.Axml.AxmlSaver.SaveDocument(xml, manifest);
            using var part = new MemoryStream();
            using (var apk = new ZipArchive(part, ZipArchiveMode.Create, leaveOpen: true))
            using (var stream = apk.CreateEntry("AndroidManifest.xml").Open())
                stream.Write(xml.ToArray());
            using var target = zip.CreateEntry(name).Open();
            target.Write(part.ToArray());
        }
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
            var pem = Signing.KeyPem(dir.File(file), "pw");
            using var loaded = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(pem, pem);
            Assert.Equal(certificate.Thumbprint, loaded.Thumbprint);
            Assert.True(loaded.HasPrivateKey, file);
        }

        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => Signing.KeyPem(dir.File("mine.p12"), "wrong"));
    }

    [Fact]
    public void ANewKeyOpensAgainAndAKeyIsFoundByItsNameAndOwnPassword()
    {
        using var dir = new TempDir();
        Signing.CreateKey(dir.File("new.p12"), "pw");
        Assert.Equal(Signing.KeyPem(dir.File("new.p12"), "pw"), Signing.KeyPem(dir.File("new.p12"), "pw", "KEY0"));
        var missing = Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => Signing.KeyPem(dir.File("new.p12"), "pw", "other"));
        Assert.Contains("key0", missing.Message, StringComparison.Ordinal);

        var jks = new Org.BouncyCastle.Security.JksStore();
        foreach (var name in new[] { "one", "two" })
        {
            Signing.CreateKey(dir.File(name), "pw");
            var pem = Signing.KeyPem(dir.File(name), "pw");
            using var rsa = System.Security.Cryptography.RSA.Create();
            rsa.ImportFromPem(pem);
            using var certificate = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(pem);
            jks.SetKeyEntry(name, Org.BouncyCastle.Security.PrivateKeyFactory.CreateKey(rsa.ExportPkcs8PrivateKey()), name.ToCharArray(), [new Org.BouncyCastle.X509.X509Certificate(certificate.RawData)]);
        }

        using (var stream = File.Create(dir.File("two.jks"))) jks.Save(stream, "store".ToCharArray());
        Assert.Equal("two", Assert.Throws<KeyPasswordException>(() => Signing.KeyPem(dir.File("two.jks"), "store", "two")).Alias);
        Assert.Equal(Signing.KeyPem(dir.File("two"), "pw"), Signing.KeyPem(dir.File("two.jks"), "store", "two", "two"));
    }

    [Fact]
    public void AMarkerThatNamesAnotherPackageIsNotTrusted()
    {
        using var dir = new TempDir();
        var folder = UnpackAndEdit(dir.File("game.apk"));
        var marker = Path.Combine(folder, ApkPackage.MarkerName);
        var text = File.ReadAllText(marker);
        foreach (var planted in new[] { text.Replace("game.apk", "other.apk", StringComparison.Ordinal), "{", "null", "{}" })
        {
            File.WriteAllText(marker, planted);
            Assert.Null(ApkPackage.FolderOf(ApkPackage.DataFile(folder)!));
        }

        File.WriteAllText(marker, text);
        Directory.Move(folder, dir.File("moved_apk"));
        Assert.Null(ApkPackage.FolderOf(ApkPackage.DataFile(dir.File("moved_apk"))!));
    }

    [Fact]
    public void AnUnpackThatFailsLeavesNoFolderAndAMarkerInThePackageIsIgnored()
    {
        using var dir = new TempDir();
        var apk = dir.File("game.apk");
        using (var zip = ZipFile.Open(apk, ZipArchiveMode.Create))
        {
            Add(zip, "assets/game.droid", "data", CompressionLevel.NoCompression);
            Add(zip, "assets/" + ApkPackage.MarkerName, "{}", CompressionLevel.NoCompression);
        }

        Assert.Throws<OperationCanceledException>(() => ApkPackage.Unpack(apk, cancellationToken: new CancellationToken(true)));
        Assert.False(Directory.Exists(ApkPackage.FolderFor(apk)));
        Assert.False(File.Exists(Path.Combine(ApkPackage.Unpack(apk, cancellationToken: TestContext.Current.CancellationToken), "assets", ApkPackage.MarkerName)));
    }

    [Fact]
    public async Task NamesThatDifferOnlyInCaseAllStayInThePackage()
    {
        using var dir = new TempDir();
        var apk = dir.File("game.apk");
        string[] names = ["assets/game.droid", "res/aB.xml", "res/Ab.xml", "Res/other.xml", "res/ab:c.xml"];
        await using (var zip = await ZipFile.OpenAsync(apk, ZipArchiveMode.Create, TestContext.Current.CancellationToken))
            foreach (var name in names) Add(zip, name, name, CompressionLevel.Optimal);

        var folder = ApkPackage.Unpack(apk, cancellationToken: TestContext.Current.CancellationToken);
        var output = await ApkPackage.BuildAsync(folder, Signing.SigningPem(dir.File("key.pem")), cancellationToken: TestContext.Current.CancellationToken);

        await using var built = await ZipFile.OpenReadAsync(output, TestContext.Current.CancellationToken);
        Assert.Equal(names, built.Entries.Select(e => e.FullName).Where(n => !n.StartsWith("META-INF/", StringComparison.Ordinal)));
        Assert.All(names, name => Assert.Equal(name, Read(built, name)));
    }

    [Fact]
    public async Task ABuildTakesAReplacedFileOfTheSameSizeAndDateAndLeavesStudiosOwnFilesOut()
    {
        using var dir = new TempDir();
        var apk = dir.File("game.apk");
        await using (var zip = await ZipFile.OpenAsync(apk, ZipArchiveMode.Create, TestContext.Current.CancellationToken))
        {
            var entry = zip.CreateEntry("assets/game.droid");
            entry.LastWriteTime = new DateTimeOffset(1981, 1, 1, 0, 0, 0, TimeSpan.Zero);
            await using var stream = await entry.OpenAsync(TestContext.Current.CancellationToken);
            await stream.WriteAsync("before"u8.ToArray(), TestContext.Current.CancellationToken);
        }

        var assets = Path.Combine(ApkPackage.Unpack(apk, cancellationToken: TestContext.Current.CancellationToken), "assets");
        await File.WriteAllTextAsync(Path.Combine(assets, "game.droid"), "after!", TestContext.Current.CancellationToken);
        File.SetLastWriteTime(Path.Combine(assets, "game.droid"), new DateTime(1981, 1, 1));
        foreach (var name in new[] { "g3mstudio_run.tmp", "game.droid.g3mnew", "song.ogg", "note.txt" }) await File.WriteAllTextAsync(Path.Combine(assets, name), new string('a', 500), TestContext.Current.CancellationToken);
        var output = await ApkPackage.BuildAsync(ApkPackage.FolderFor(apk), Signing.SigningPem(dir.File("key.pem")), cancellationToken: TestContext.Current.CancellationToken);

        await using (var built = await ZipFile.OpenReadAsync(output, TestContext.Current.CancellationToken))
        {
            Assert.Equal("after!", Read(built, "assets/game.droid"));
            Assert.Equal(["assets/game.droid", "assets/note.txt", "assets/song.ogg"], built.Entries.Select(e => e.FullName).Where(n => n.StartsWith("assets/", StringComparison.Ordinal)));
            Assert.Equal(500, built.GetEntry("assets/song.ogg")!.CompressedLength);
            Assert.True(built.GetEntry("assets/note.txt")!.CompressedLength < 500);
        }

        File.Copy(output, apk, overwrite: true); // another version under the same name
        Assert.Throws<InvalidOperationException>(() => ApkPackage.Unpack(apk, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void APackageWithTheSameNameTwiceIsRefused()
    {
        using var dir = new TempDir();
        using (var zip = ZipFile.Open(dir.File("game.apk"), ZipArchiveMode.Create))
        {
            Add(zip, "assets/game.droid", "shown", CompressionLevel.NoCompression);
            Add(zip, "assets/game.droid", "hidden", CompressionLevel.NoCompression);
        }

        Assert.Throws<InvalidDataException>(() => ApkPackage.Unpack(dir.File("game.apk"), cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("xapk")]
    [InlineData("apks")]
    [InlineData("apkm")]
    public async Task EverySplitIsSignedAndOnlyTheGamePartIsEdited(string extension)
    {
        using var dir = new TempDir();
        var package = dir.File("game." + extension);
        await using (var outer = await ZipFile.OpenAsync(package, ZipArchiveMode.Create, TestContext.Current.CancellationToken))
        {
            Add(outer, "manifest.json", "{}", CompressionLevel.Optimal);
            foreach (var name in new[] { "base.apk", "parts/data.apk" })
            {
                var file = dir.File(Path.GetFileName(name));
                await using (var part = await ZipFile.OpenAsync(file, ZipArchiveMode.Create, TestContext.Current.CancellationToken))
                    Add(part, name == "base.apk" ? "classes.dex" : "assets/game.droid", "original", CompressionLevel.NoCompression);
                await outer.CreateEntryFromFileAsync(file, name, TestContext.Current.CancellationToken);
            }
        }

        var token = TestContext.Current.CancellationToken;
        var folder = ApkPackage.Unpack(package, cancellationToken: token);
        await File.WriteAllTextAsync(ApkPackage.DataFile(folder)!, "changed", token);
        var output = await ApkPackage.BuildAsync(folder, Signing.SigningPem(dir.File("test.pem")), cancellationToken: token);
        await using var built = await ZipFile.OpenReadAsync(output, token);
        Assert.Equal("{}", Read(built, "manifest.json"));
        foreach (var name in new[] { "base.apk", "parts/data.apk" })
        {
            var file = dir.File(Path.GetFileName(name));
            var item = built.GetEntry(name);
            Assert.NotNull(item);
            await item.ExtractToFileAsync(file, overwrite: true, token);
            await using var part = await ZipFile.OpenReadAsync(file, token);
            Assert.NotNull(part.GetEntry("META-INF/CERT.RSA"));
            if (name == "base.apk") Assert.Equal("original", Read(part, "classes.dex"));
            else Assert.Equal("changed", Read(part, "assets/game.droid"));
        }
    }

    [Fact]
    public void ManifestEditsKeepThePermissionAndUseTheRequestedVersionAndNames()
    {
        using var dir = new TempDir();
        var android = new Uri("http://schemas.android.com/apk/res/android");
        var root = new QuestPatcher.Axml.AxmlElement("manifest");
        root.DeclaredNamespaces["android"] = android;
        root.Attributes.Add(new QuestPatcher.Axml.AxmlAttribute("package", null, null, "org.game"));
        root.Children.Add(new QuestPatcher.Axml.AxmlElement("application"));
        root.Children.Add(new QuestPatcher.Axml.AxmlElement("uses-permission"));
        using (var input = File.Create(dir.File("in.xml"))) QuestPatcher.Axml.AxmlSaver.SaveDocument(input, root);
        ApkPackage.Rename(dir.File("in.xml"), dir.File("out.xml"), "", new Core.Packages.ApkEdits("org.other", "2.0", 23, "Other"));
        using var stream = File.OpenRead(dir.File("out.xml"));
        var edited = QuestPatcher.Axml.AxmlLoader.LoadDocument(stream);
        Assert.Equal("org.other", edited.Attributes.Single(a => a.Name == "package").Value);
        Assert.Equal("2.0", edited.Attributes.Single(a => a.Name == "versionName").Value);
        Assert.Equal(23, edited.Attributes.Single(a => a.Name == "versionCode").Value);
        Assert.Equal("Other", edited.Children.First().Attributes.Single().Value);
        Assert.Equal("uses-permission", edited.Children.Last().Name);
    }

    [Fact]
    public void EachGameKeepsItsKeyAndNameWithoutChangingTheDefault()
    {
        var settings = new Core.Settings.AppSettings { ApkKeyPath = "default.p12" };
        var options = settings.SigningFor("a") with { Path = "own.jks", Alias = "one", Edits = new Core.Packages.ApkEdits(Label: "My app") };
        settings = settings.WithSigning("a", options);
        Assert.Equal(options, settings.SigningFor("a"));
        Assert.Equal("default.p12", settings.SigningFor("b").Path);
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
        Assert.NotEqual("old signature".Length, built.GetEntry("META-INF/CERT.RSA")?.Length);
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


    [Fact]
    public async Task ARenamedSplitPackageNamesItsNewSelfInItsListingAndExpansionFile()
    {
        using var dir = new TempDir();
        var token = TestContext.Current.CancellationToken;
        var package = dir.File("game.xapk");
        WritePackage(package, ("com.game.apk", null), ("config.apk", "config.arm64_v8a"));
        await using (var zip = await ZipFile.OpenAsync(package, ZipArchiveMode.Update, token))
        {
            var part = dir.File("data.apk");
            await zip.GetEntry("com.game.apk")!.ExtractToFileAsync(part, token);
            await using (var apk = await ZipFile.OpenAsync(part, ZipArchiveMode.Update, token)) Add(apk, "assets/game.droid", "data", CompressionLevel.NoCompression);
            zip.GetEntry("com.game.apk")!.Delete();
            await zip.CreateEntryFromFileAsync(part, "com.game.apk", token);
            Add(zip, "Android/obb/com.game/main.3.com.game.obb", "expansion", CompressionLevel.NoCompression);
            Add(zip, "manifest.json", """{"package_name":"com.game","version_code":"3","version_name":"1.0","name":"Game","expansions":[{"file":"Android/obb/com.game/main.3.com.game.obb","install_path":"Android/obb/com.game/main.3.com.game.obb"},{"file":"main.3.com.game.obb","install_path":"Android/obb/com.game"}]}""", CompressionLevel.Optimal);
            Add(zip, "notmain.3.com.game.obb", "other", CompressionLevel.NoCompression);
        }

        var folder = ApkPackage.Unpack(package, cancellationToken: token);
        var output = await ApkPackage.BuildAsync(folder, Signing.SigningPem(dir.File("test.pem")), edits: new Core.Packages.ApkEdits("org.other", "2.0", 7), cancellationToken: token);

        await using var built = await ZipFile.OpenReadAsync(output, token);
        Assert.Contains("Android/obb/org.other/main.7.org.other.obb", built.Entries.Select(e => e.FullName));
        Assert.Equal("expansion", Read(built, "Android/obb/org.other/main.7.org.other.obb"));
        Assert.Equal("""{"package_name":"org.other","version_code":"7","version_name":"2.0","name":"Game","expansions":[{"file":"Android/obb/org.other/main.7.org.other.obb","install_path":"Android/obb/org.other/main.7.org.other.obb"},{"file":"main.7.org.other.obb","install_path":"Android/obb/org.other"}]}""", Read(built, "manifest.json"));
        Assert.Equal("other", Read(built, "notmain.3.com.game.obb"));
    }


    [Fact]
    public async Task ANewVersionOfAGameKeepsItsSettings()
    {
        using var dir = new TempDir();
        var token = TestContext.Current.CancellationToken;
        var games = new List<string>();
        foreach (var version in new[] { "one", "two" })
        {
            var package = dir.File(version + ".xapk");
            WritePackage(package, ("com.game.apk", null));
            var part = dir.File(version + ".apk");
            await using (var zip = await ZipFile.OpenReadAsync(package, token)) await zip.GetEntry("com.game.apk")!.ExtractToFileAsync(part, token);
            await using (var apk = await ZipFile.OpenAsync(part, ZipArchiveMode.Update, token)) Add(apk, "assets/game.droid", version, CompressionLevel.NoCompression);
            games.Add(ApkPackage.GameId(ApkPackage.Unpack(part, cancellationToken: token)));
        }

        Assert.Equal(["com.game", "com.game"], games);
    }

    [Theory]
    [InlineData("", "", false)]
    [InlineData("", "com.game", false)]
    [InlineData(".mod", "", true)]
    [InlineData("", "com.other", true)]
    public void OnlyAnotherPackageNameInstallsAlongside(string suffix, string package, bool alongside) =>
        Assert.Equal(alongside, ApkPackage.Alongside("com.game", suffix, new Core.Packages.ApkEdits(package)));

    [Fact]
    public async Task TwoPackagesOfOneNameGetAFolderEach()
    {
        using var dir = new TempDir();
        var token = TestContext.Current.CancellationToken;
        await using (var zip = await ZipFile.OpenAsync(dir.File("game.apk"), ZipArchiveMode.Create, token)) Add(zip, "assets/game.droid", "data", CompressionLevel.NoCompression);
        var split = dir.File("game.xapk");
        await using (var zip = await ZipFile.OpenAsync(split, ZipArchiveMode.Create, token)) await zip.CreateEntryFromFileAsync(dir.File("game.apk"), "base.apk", token);
        var first = ApkPackage.Unpack(dir.File("game.apk"), cancellationToken: token);

        var second = ApkPackage.Unpack(split, cancellationToken: token);

        Assert.NotEqual(first, second);
        Assert.Equal(second, ApkPackage.Unpack(split, cancellationToken: token));
        Assert.Equal(second, ApkPackage.FolderOf(ApkPackage.DataFile(second)!));
    }

    [Fact]
    public async Task APackageNeverTakesTheFolderAnotherOneUnpackedInto()
    {
        using var dir = new TempDir();
        var token = TestContext.Current.CancellationToken;
        await using (var zip = await ZipFile.OpenAsync(dir.File("game.apk"), ZipArchiveMode.Create, token)) Add(zip, "assets/game.droid", "plain", CompressionLevel.NoCompression);
        var named = dir.File("game.apk.xapk"); // its plain folder is the second folder name of game.apk
        await using (var zip = await ZipFile.OpenAsync(named, ZipArchiveMode.Create, token)) await zip.CreateEntryFromFileAsync(dir.File("game.apk"), "base.apk", token);
        var other = ApkPackage.Unpack(named, cancellationToken: token);

        var folder = ApkPackage.Unpack(dir.File("game.apk"), cancellationToken: token);

        Assert.NotEqual(other, folder);
    }
}
