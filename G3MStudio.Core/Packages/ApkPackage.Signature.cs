using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography.X509Certificates;
using Org.BouncyCastle.Cms;

namespace G3MStudio.Core.Packages;

public static partial class ApkPackage
{
    // Signature schemes 3.1, 3 and 2 of the APK signing block, newest first: Android checks the newest one it knows.
    private static readonly uint[] BlockSchemes = [0x1b93ad61, 0xf05368c0, 0x7109871a];

    public static bool SameSigner(string folder, string key)
    {
        if (Read(folder) is not { } manifest) return false;
        using var certificate = X509Certificate2.CreateFromPem(key);
        if (manifest.Part is null) return Matches(manifest.Apk, certificate);
        using var package = ZipFile.OpenRead(manifest.Apk);
        if (package.GetEntry(manifest.Part) is not { } part) return false;
        var temp = Path.Join(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".apk");
        try
        {
            part.ExtractToFile(temp);
            return Matches(temp, certificate);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private static bool Matches(string apk, X509Certificate2 certificate)
    {
        try
        {
            using (var stream = File.OpenRead(apk))
                if (BlockCertificate(stream) is { } signer) return signer.AsSpan().SequenceEqual(certificate.RawData);
            using var package = ZipFile.OpenRead(apk);
            var blocks = package.Entries.Where(e => G3MLib.Packages.ApkPackage.IsSignature(e.FullName) &&
                Path.GetExtension(e.Name).ToUpperInvariant() is ".RSA" or ".EC" or ".DSA").ToList();
            if (blocks is not [{ Length: <= 4194304 } block]) return false;
            using var content = block.Open();
            var signed = new CmsSignedData(content);
            var signers = signed.GetSignerInfos().GetSigners();
            return signers.Count == 1 && signed.GetCertificates().EnumerateMatches(signers.Single().SignerID)
                .Any(c => c.GetEncoded().AsSpan().SequenceEqual(certificate.RawData));
        }
        catch (Exception e) when (e is CmsException or IOException or InvalidDataException or ArgumentException or InvalidOperationException or OverflowException)
        {
            return false;
        }
    }

    // The certificate of the only signer in the signing block (https://source.android.com/docs/security/features/apksigning/v3);
    // null without such a block, empty when it has no single signer. A damaged block throws.
    private static byte[]? BlockCertificate(Stream apk)
    {
        var tail = new byte[(int)Math.Min(apk.Length, 22 + ushort.MaxValue)];
        apk.Seek(-tail.Length, SeekOrigin.End);
        apk.ReadExactly(tail);
        var end = tail.Length - 22;
        while (end >= 0 && BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end)) != 0x06054b50) end--;
        if (end < 0) return null;
        long directory = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end + 16));
        if (directory < 32 || directory > apk.Length) return null;
        var footer = new byte[24];
        apk.Position = directory - footer.Length;
        apk.ReadExactly(footer);
        if (!footer.AsSpan(8).SequenceEqual("APK Sig Block 42"u8)) return null;
        var size = BinaryPrimitives.ReadInt64LittleEndian(footer);
        if (size < footer.Length || size > Math.Min(directory - 8, 16 << 20)) throw new InvalidDataException();
        var block = new byte[size - footer.Length];
        apk.Position = directory - size;
        apk.ReadExactly(block);

        var schemes = new Dictionary<uint, byte[]>();
        for (ReadOnlySpan<byte> pairs = block; pairs.Length >= 12;)
        {
            var length = checked((int)BinaryPrimitives.ReadUInt64LittleEndian(pairs));
            schemes[BinaryPrimitives.ReadUInt32LittleEndian(pairs[8..])] = pairs.Slice(12, length - 4).ToArray();
            pairs = pairs[(8 + length)..];
        }

        if (BlockSchemes.FirstOrDefault(schemes.ContainsKey) is not (var scheme and not 0)) return null;
        ReadOnlySpan<byte> value = schemes[scheme];
        var signers = Prefixed(ref value);
        var signer = Prefixed(ref signers);
        if (!signers.IsEmpty) return [];
        var signedData = Prefixed(ref signer);
        Prefixed(ref signedData); // digests
        var certificates = Prefixed(ref signedData);
        return Prefixed(ref certificates).ToArray();
    }

    private static ReadOnlySpan<byte> Prefixed(ref ReadOnlySpan<byte> from)
    {
        var length = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(from));
        var value = from.Slice(4, length);
        from = from[(4 + length)..];
        return value;
    }
}
