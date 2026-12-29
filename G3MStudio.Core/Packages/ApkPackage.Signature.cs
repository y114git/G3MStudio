using System.IO.Compression;
using System.Security.Cryptography.X509Certificates;
using Org.BouncyCastle.Cms;

namespace G3MStudio.Core.Packages;

public static partial class ApkPackage
{
    public static bool SameSigner(string folder, string key)
    {
        if (Read(folder) is not { } manifest) return false;
        using var certificate = X509Certificate2.CreateFromPem(key);
        using var package = ZipFile.OpenRead(manifest.Apk);
        if (manifest.Part is null) return Matches(package, certificate);
        if (package.GetEntry(manifest.Part) is not { } part) return false;
        var temp = Path.Join(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".apk");
        try
        {
            part.ExtractToFile(temp);
            using var apk = ZipFile.OpenRead(temp);
            return Matches(apk, certificate);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private static bool Matches(ZipArchive package, X509Certificate2 certificate)
    {
        var blocks = package.Entries.Where(e => G3MLib.Packages.ApkPackage.IsSignature(e.FullName) &&
            Path.GetExtension(e.Name).ToUpperInvariant() is ".RSA" or ".EC" or ".DSA").ToList();
        if (blocks is not [{ Length: <= 4194304 } block]) return false;
        try
        {
            using var stream = block.Open();
            var signed = new CmsSignedData(stream);
            var signers = signed.GetSignerInfos().GetSigners();
            return signers.Count == 1 && signed.GetCertificates().EnumerateMatches(signers.Single().SignerID)
                .Any(c => c.GetEncoded().AsSpan().SequenceEqual(certificate.RawData));
        }
        catch (Exception e) when (e is CmsException or IOException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }
}
