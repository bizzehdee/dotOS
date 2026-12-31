using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;

namespace DotOS.Tools.Sign;

/// <summary>
/// Signs images built under the safe rules (#45, plan P1 and P2) with ECDSA over P-384 and SHA-384, and checks such
/// signatures. A signature is a small text record beside the image (<c>&lt;image&gt;.sig</c>): format, algorithm, the
/// key's SHA-256 fingerprint, the program's name and kind, the image's SHA-384, for a driver its manifest's SHA-384 (#50),
/// then an IEEE P1363 signature over the UTF-8 bytes of every line before it. The build key lives in the user's data directory, never in the repository.
/// </summary>
public static class Signer
{
    public const string FormatLine = "dotos-signature 1";
    public const string AlgorithmName = "ecdsa-p384-sha384";
    public const string PrivateKeyFile = "build-key.pem";
    public const string PublicKeyFile = "build-key.pub";

    /// <summary>The project kinds whose images may be signed: the safe ones (src/Directory.Build.targets).</summary>
    public static readonly string[] SafeKinds = ["Subsystem", "Driver", "App", "Library"];

    /// <summary>The key directory: <c>DK_SIGNING_KEY_DIR</c> if set, else <c>dotos/keys</c> in the user's local data directory, or <c>dotkernel/keys</c>
    /// there when that has a key and the other has not: it was made before the system had its name (#188).</summary>
    public static string KeyDirectory()
    {
        var overridden = Environment.GetEnvironmentVariable("DK_SIGNING_KEY_DIR");
        if (!string.IsNullOrEmpty(overridden))
            return overridden;
        var data = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
        return KeyDirectory(data);
    }

    internal static string KeyDirectory(string data)
    {
        var directory = Path.Combine(data, "dotos", "keys");
        var old = Path.Combine(data, "dotkernel", "keys");
        return !File.Exists(Path.Combine(directory, PrivateKeyFile)) && File.Exists(Path.Combine(old, PrivateKeyFile)) ? old : directory;
    }

    /// <summary>
    /// Creates the key pair in <paramref name="directory"/> unless a private key is already there, which is never
    /// overwritten. The directory and the private key are readable by their owner only. Returns the public key's fingerprint.
    /// </summary>
    public static string EnsureKey(string directory)
    {
        EnsureDirectory(directory);
        var privatePath = Path.Combine(directory, PrivateKeyFile);
        if (!File.Exists(privatePath))
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
            WritePrivate(privatePath, key.ExportPkcs8PrivateKeyPem());
        }

        using var loaded = LoadPrivateKey(directory);
        var publicPem = loaded.ExportSubjectPublicKeyInfoPem();
        File.WriteAllText(Path.Combine(directory, PublicKeyFile), publicPem);
        return Fingerprint(loaded);
    }

    // Readable by its owner only.
    internal static void EnsureDirectory(string directory)
    {
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(directory);
        else
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    internal static void WritePrivate(string path, string pem)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            using var file = new FileStream(path, options);
            using var writer = new StreamWriter(file, new UTF8Encoding(false));
            writer.Write(pem);
        }
        catch (IOException) when (File.Exists(path))
        {
            // Another build made it first: keep theirs.
        }
    }

    /// <summary>
    /// The reason <paramref name="ilAssembly"/> may not be signed as kind <paramref name="kind"/>, or null when it may: a
    /// trusted or test kind, a module compiled with unsafe code enabled (the compiler marks it with
    /// <c>UnverifiableCodeAttribute</c>), or a reference to <c>Unsafe</c> or the runtime's <c>Internal.Runtime</c> types.
    /// </summary>
    public static string? RefusalReason(string ilAssembly, string kind)
    {
        if (Array.IndexOf(SafeKinds, kind) < 0)
            return $"'{kind}' is not a safe project kind; only {string.Join(", ", SafeKinds)} images are signed";

        using var stream = File.OpenRead(ilAssembly);
        using var pe = new PEReader(stream);
        if (!pe.HasMetadata)
            return "the IL file has no metadata";
        var metadata = pe.GetMetadataReader();
        foreach (var handle in metadata.GetCustomAttributes(EntityHandle.ModuleDefinition))
        {
            if (AttributeTypeName(metadata, metadata.GetCustomAttribute(handle)) == "System.Security.UnverifiableCodeAttribute")
                return "the module was compiled with unsafe code enabled";
        }

        foreach (var handle in metadata.TypeReferences)
        {
            var reference = metadata.GetTypeReference(handle);
            var name = metadata.GetString(reference.Namespace) + "." + metadata.GetString(reference.Name);
            if (name == "System.Runtime.CompilerServices.Unsafe" || name.StartsWith("Internal.Runtime.", StringComparison.Ordinal))
                return $"the module refers to {name}";
        }

        return null;
    }

    /// <summary>
    /// The signature record for <paramref name="image"/>, signed with the key in <paramref name="keyDirectory"/>. With a
    /// <paramref name="manifest"/> (a driver's, #50) the record also carries its SHA-384, so one signature binds the image
    /// and its manifest and neither can be swapped for another's.
    /// </summary>
    public static string Sign(string image, string name, string kind, string keyDirectory, string? manifest = null)
    {
        if (name.Contains('\n') || kind.Contains('\n'))
            throw new ArgumentException("a name or kind cannot hold a line break");
        using var key = LoadPrivateKey(keyDirectory);
        var body = Body(Fingerprint(key), name, kind, Hash(image));
        if (manifest != null)
            body += "manifest-sha384 " + Hash(manifest) + "\n";
        var signature = key.SignData(Encoding.UTF8.GetBytes(body), HashAlgorithmName.SHA384, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return body + "signature " + Convert.ToBase64String(signature) + "\n";
    }

    /// <summary>
    /// Why <paramref name="record"/> does not sign <paramref name="image"/> (and, for a driver, its <paramref name="manifest"/>)
    /// for <paramref name="publicKeyPem"/>, or null when it does. A record that covers a manifest verifies only with that
    /// manifest, and one that does not, only without.
    /// </summary>
    public static string? VerificationFailure(string image, string record, string publicKeyPem, string? manifest = null)
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(publicKeyPem);
        if (key.KeySize != 384)
            return "the public key is not a P-384 key";

        var lines = record.Replace("\r\n", "\n").Split('\n');
        if (lines.Length < 8 || lines[0] != FormatLine || lines[1] != "algorithm " + AlgorithmName)
            return "not a signature record this tool reads";
        if (lines[2] != "key " + Fingerprint(key))
            return "signed with another key";
        if (!lines[3].StartsWith("name ", StringComparison.Ordinal) || !lines[4].StartsWith("kind ", StringComparison.Ordinal))
            return "the record names no program";
        if (lines[5] != "sha384 " + Hash(image))
            return "the image differs from the one signed";
        var signatureLine = 6;
        var coversManifest = lines[6].StartsWith("manifest-sha384 ", StringComparison.Ordinal);
        if (coversManifest != (manifest != null))
            return coversManifest ? "the record covers a manifest, which was not given" : "the record covers no manifest";
        if (coversManifest)
        {
            if (lines.Length < 9 || lines[6] != "manifest-sha384 " + Hash(manifest!))
                return "the manifest differs from the one signed";
            signatureLine = 7;
        }

        if (!lines[signatureLine].StartsWith("signature ", StringComparison.Ordinal))
            return "the record has no signature";

        var body = string.Join("\n", lines[..signatureLine]) + "\n";
        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(lines[signatureLine]["signature ".Length..]);
        }
        catch (FormatException)
        {
            return "the signature is not base64";
        }

        return key.VerifyData(Encoding.UTF8.GetBytes(body), signature, HashAlgorithmName.SHA384, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
            ? null
            : "the signature does not match";
    }

    public static string Fingerprint(ECDsa key) => Convert.ToHexStringLower(SHA256.HashData(key.ExportSubjectPublicKeyInfo()));

    private static string Body(string fingerprint, string name, string kind, string hash) =>
        $"{FormatLine}\nalgorithm {AlgorithmName}\nkey {fingerprint}\nname {name}\nkind {kind}\nsha384 {hash}\n";

    private static string Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA384.HashData(stream));
    }

    internal static ECDsa LoadPrivateKey(string directory)
    {
        var key = ECDsa.Create();
        key.ImportFromPem(File.ReadAllText(Path.Combine(directory, PrivateKeyFile)));
        if (key.KeySize != 384)
            throw new CryptographicException("the build key is not a P-384 key");
        return key;
    }

    private static string AttributeTypeName(MetadataReader metadata, CustomAttribute attribute)
    {
        switch (attribute.Constructor.Kind)
        {
            case HandleKind.MemberReference:
                var member = metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
                if (member.Parent.Kind == HandleKind.TypeReference)
                {
                    var type = metadata.GetTypeReference((TypeReferenceHandle)member.Parent);
                    return metadata.GetString(type.Namespace) + "." + metadata.GetString(type.Name);
                }

                return string.Empty;
            case HandleKind.MethodDefinition:
                var method = metadata.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor);
                var definition = metadata.GetTypeDefinition(method.GetDeclaringType());
                return metadata.GetString(definition.Namespace) + "." + metadata.GetString(definition.Name);
            default:
                return string.Empty;
        }
    }
}
