using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DotOS.Crypto;

namespace DotOS.Tools.Sign;

/// <summary>
/// The key for UEFI's Secure Boot, and what makes a disk start with it (#106): the hash of every kernel and initrd in
/// <c>limine.conf</c>, the hash of that in Limine, and Limine signed.
/// </summary>
public static class SecureBoot
{
    public const string PrivateKeyFile = "secure-boot-key.pem";
    public const string CertificateFile = "secure-boot.cer";

    // Every firmware with Secure Boot takes RSA with 2048 bits and SHA-256; few take more.
    private const int KeyBits = 2048;
    private const int ValidYears = 30;          // the firmware does not look at it

    private const string LocalFile = "boot():/";

    // The other system's loader (#166): it is not known here, and the firmware checks its signature when this one starts it.
    private const string OtherLoaders = "EFI/PREVIOUS/";
    private static readonly byte[] ConfigHashMark = "++CONFIG_B2SUM_SIGNATURE++"u8.ToArray();
    private const int ConfigHashDigits = 128;

    /// <summary>Creates the key and its certificate in <paramref name="directory"/> unless a key is there, which is never overwritten.</summary>
    public static void EnsureKey(string directory)
    {
        Signer.EnsureDirectory(directory);
        var privatePath = Path.Combine(directory, PrivateKeyFile);
        var certificatePath = Path.Combine(directory, CertificateFile);
        if (!File.Exists(privatePath))
        {
            using var made = RSA.Create(KeyBits);
            Signer.WritePrivate(privatePath, made.ExportPkcs8PrivateKeyPem());
        }

        // The same key always has a certificate that the firmware may know already, so that is kept too.
        if (File.Exists(certificatePath))
            return;
        using var key = LoadKey(directory);
        var request = new CertificateRequest("CN=dotOS Secure Boot", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.3")], false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        var start = DateTimeOffset.UtcNow.Date;
        using var certificate = request.CreateSelfSigned(start, start.AddYears(ValidYears));
        File.WriteAllBytes(certificatePath, certificate.RawData);
    }

    public static byte[] Certificate(string directory) => File.ReadAllBytes(Path.Combine(directory, CertificateFile));

    /// <summary>
    /// Writes <c>limine.conf</c> with the hashes, and the loaders from <paramref name="esp"/> that take no other and are signed, to
    /// <paramref name="output"/>. <paramref name="esp"/> is the tree of files that the disk will have, and is not changed.
    /// </summary>
    public static void Seal(string esp, string configFile, string output, string keyDirectory)
    {
        var (config, loaders) = Seal(esp, WithHashes(File.ReadAllText(configFile), path => File.ReadAllBytes(Path.Combine(esp, path))), keyDirectory);
        Directory.CreateDirectory(output);
        File.WriteAllBytes(Path.Combine(output, "limine.conf"), config);
        foreach (var (name, loader) in loaders)
            File.WriteAllBytes(Path.Combine(output, name), loader);
    }

    /// <summary>A configuration that has its hashes, as it goes on the disk, and the loaders that take no other, by their files' names.</summary>
    internal static (byte[] Config, Dictionary<string, byte[]> Loaders) Seal(string esp, string configText, string keyDirectory)
    {
        using var key = LoadKey(keyDirectory);
        using var certificate = X509CertificateLoader.LoadCertificate(Certificate(keyDirectory));
        var config = Encoding.UTF8.GetBytes(configText);
        var loaders = Directory.GetFiles(Path.Combine(esp, "EFI", "BOOT"), "BOOT*.EFI");
        if (loaders.Length == 0)
            throw new InvalidDataException($"no loader in {esp}");

        return (config, loaders.ToDictionary(loader => Path.GetFileName(loader), loader => Authenticode.Sign(ForConfig(File.ReadAllBytes(loader), config), certificate, key)));
    }

    /// <summary>The configuration with the hash of each file on the disk that it names, but for another loader.</summary>
    internal static string WithHashes(string config, Func<string, byte[]> read)
    {
        var lines = config.Split('\n');
        var hashes = new Dictionary<string, string>();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            var start = line.IndexOf(LocalFile, StringComparison.Ordinal);
            if (start < 0 || line.StartsWith('#'))
                continue;
            var path = line[(start + LocalFile.Length)..];
            if (path.Contains('#') || path.Contains("${", StringComparison.Ordinal))
                throw new InvalidDataException($"'{line}' has a hash already, or a macro that stands for several files");
            if (path.StartsWith(OtherLoaders, StringComparison.Ordinal))
                continue;
            if (!hashes.TryGetValue(path, out var hash))
                hashes[path] = hash = Blake2bHex(read(path));
            lines[i] = lines[i].TrimEnd() + "#" + hash;
        }

        return string.Join('\n', lines);
    }

    /// <summary>Limine with the hash of the one configuration that it takes from now on.</summary>
    internal static byte[] ForConfig(byte[] loader, byte[] config)
    {
        var mark = loader.AsSpan().IndexOf(ConfigHashMark);
        if (mark < 0 || mark + ConfigHashMark.Length + ConfigHashDigits > loader.Length || loader.AsSpan(mark + 1).IndexOf(ConfigHashMark) >= 0)
            throw new InvalidDataException("the loader has not exactly one place for the hash of its configuration");
        var sealedLoader = (byte[])loader.Clone();
        Encoding.ASCII.GetBytes(Blake2bHex(config)).CopyTo(sealedLoader, mark + ConfigHashMark.Length);
        return sealedLoader;
    }

    internal static string Blake2bHex(ReadOnlySpan<byte> data)
    {
        var hash = new byte[Blake2b.MaxHashBytes];
        var hasher = new Blake2b(hash.Length);
        hasher.Append(data);
        hasher.Finish(hash);
        return Convert.ToHexStringLower(hash);
    }

    internal static RSA LoadKey(string directory)
    {
        var key = RSA.Create();
        key.ImportFromPem(File.ReadAllText(Path.Combine(directory, PrivateKeyFile)));
        return key;
    }
}
