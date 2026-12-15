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

        var output = await ApkPackage.BuildAsync(folder, ApkPackage.SigningPem(dir.File("key.pem")), TestContext.Current.CancellationToken);

        Assert.Equal(dir.File("game-modded.apk"), output);
        CheckBuilt(output, dir.File("game.apk"));
    }

    private static string UnpackAndEdit(string apk)
    {
        using (var zip = ZipFile.Open(apk, ZipArchiveMode.Create))
        {
            Add(zip, "assets/game.droid", "data", CompressionLevel.NoCompression);
            Add(zip, "assets/gone.txt", "gone", CompressionLevel.Optimal);
            Add(zip, "classes.dex", "dex", CompressionLevel.Optimal);
            Add(zip, "META-INF/CERT.RSA", "old signature", CompressionLevel.Optimal);
        }

        var folder = ApkPackage.Unpack(apk);
        var data = ApkPackage.DataFile(folder);
        Assert.Equal(Path.Combine(folder, "assets", "game.droid"), data);
        Assert.Equal(folder, ApkPackage.FolderOf(data!));
        File.WriteAllText(data!, "edited");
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
        using var original = ZipFile.OpenRead(apk);
        Assert.Equal("data", Read(original, "assets/game.droid")); // the original stays as it was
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
