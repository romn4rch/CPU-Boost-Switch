using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace CPUBoostSwitch;

// The exact two filenames bind the product, version and distribution to the signature.
// This product has one architecture (win-x64). Never accept an arbitrary asset name.
internal sealed record ReleaseManifest(string PortableHash, string SetupHash)
{
    internal static string Asset(Version version, bool setup) =>
        $"CPUBoostSwitch_{(setup ? "Setup" : "Portable")}_{version}.exe";

    internal static string PinnedKey()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("CPUBoostSwitch.ReleaseKey")
            ?? throw new InvalidDataException("Release public key missing.");
        using var reader = new StreamReader(stream);
        var key = reader.ReadToEnd().Trim();
        if (key.Length == 0 || key == "UNCONFIGURED")
            throw new InvalidOperationException("Ключ подписи обновлений не настроен.");
        return key;
    }

    internal static ReleaseManifest Verify(Version current, Version version, byte[] sums, byte[] signature, string key)
    {
        if (version <= current || version.Build < 0 || version.Revision != -1)
            throw new InvalidDataException("Invalid release version.");

        using var rsa = RSA.Create();
        var spki = Convert.FromBase64String(key);
        rsa.ImportSubjectPublicKeyInfo(spki, out var read);
        if (read != spki.Length || rsa.KeySize < 3072 ||
            !rsa.VerifyData(sums, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
            throw new CryptographicException("Недействительная подпись обновления.");

        var lines = Encoding.ASCII.GetString(sums).Split('\n');
        if (lines.Length != 3 || lines[2].Length != 0)
            throw new InvalidDataException("Expected exactly two signed checksums.");

        string Digest(string line, bool setup)
        {
            if (line.Length < 66 || line[64..] != "  " + Asset(version, setup))
                throw new InvalidDataException("Unexpected signed asset name.");
            return Convert.ToHexString(Convert.FromHexString(line[..64]));
        }
        return new(Digest(lines[0], false), Digest(lines[1], true));
    }

    // Caller keeps the handle alive through process creation. Portable replacement
    // requires closing it first, so both paths must also be protected by ACLs.
    internal static FileStream OpenVerified(string path, string expected)
    {
        var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (Convert.ToHexString(SHA256.HashData(file)) != expected)
                throw new InvalidDataException("Контрольная сумма не совпала: файл повреждён при загрузке или подменён. Обновление отменено.");
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }
}
