using System.Buffers.Binary;
using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text;

namespace DotKernel.Tools.Sign;

/// <summary>A file to go into a package, for one architecture or <c>any</c>.</summary>
public sealed record PackagedFile(string Architecture, string Path, byte[] Content);

/// <summary>
/// Makes <c>.dkpkg</c> packages (#78; docs/toolchain.md, "Packages"): a signed text that lists every file with its length and SHA-384, and then the
/// files. The Package subsystem's PackageHeader reads them.
/// </summary>
public static class Packager
{
    public const string FormatLine = "dotkernel-package 1";
    public const string ProgramPath = "program.tar";

    private const string KindStart = "kind ";

    private static readonly byte[] s_magic = "DKPKG1\n\0"u8.ToArray();

    /// <summary>
    /// An architecture's program as the package carries it: a ustar archive of the ELF, its manifest and the signature record beside it, without
    /// anything of the machine that made it.
    /// </summary>
    public static PackagedFile Program(string architecture, string image, string name) =>
        new(architecture, ProgramPath, Archive([(name, image), (name + ".manifest", image + ".manifest"), (name + ".sig", image + ".sig")]));

    /// <summary>
    /// A driver as it is on the disk and in a package (#80): its files under the names that they have in the initrd, so that the Device subsystem
    /// reads both alike.
    /// </summary>
    public static PackagedFile Driver(string architecture, string image, string name)
    {
        var directory = $"drivers/{name}/driver.";
        return new(architecture, ProgramPath,
            Archive([(directory + "elf", image), (directory + "manifest", image + ".manifest"), (directory + "elf.sig", image + ".sig")]));
    }

    /// <summary>The kind that a program was signed as, from the record beside it.</summary>
    public static string KindOf(string image) =>
        File.ReadLines(image + ".sig").FirstOrDefault(line => line.StartsWith(KindStart, StringComparison.Ordinal))?[KindStart.Length..] ?? "";

    private static byte[] Archive(IEnumerable<(string Name, string Path)> files)
    {
        using var stream = new MemoryStream();
        using (var archive = new TarWriter(stream, TarEntryFormat.Ustar, leaveOpen: true))
        {
            foreach (var (name, path) in files)
            {
                using var content = new MemoryStream(File.ReadAllBytes(path));
                archive.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, name) { DataStream = content, ModificationTime = DateTimeOffset.UnixEpoch });
            }
        }

        return stream.ToArray();
    }

    /// <summary>The package, signed with the key in <paramref name="keyDirectory"/>.</summary>
    public static byte[] Pack(string kind, string name, string version, IReadOnlyList<PackagedFile> files, string keyDirectory)
    {
        using var key = Signer.LoadPrivateKey(keyDirectory);
        var text = new StringBuilder();
        text.Append(FormatLine).Append("\nalgorithm ").Append(Signer.AlgorithmName).Append("\nkey ").Append(Signer.Fingerprint(key))
            .Append("\nkind ").Append(kind).Append("\nname ").Append(name).Append("\nversion ").Append(version).Append('\n');
        foreach (var file in files)
            text.Append("file ").Append(file.Architecture).Append(' ').Append(file.Content.Length).Append(' ')
                .Append(Convert.ToHexStringLower(SHA384.HashData(file.Content))).Append(' ').Append(file.Path).Append('\n');
        return Assemble(text.ToString(), files, key);
    }

    /// <summary>Signs <paramref name="text"/> as it is; apart, so that tests can sign what <see cref="Pack"/> would not write.</summary>
    public static byte[] Assemble(string text, IReadOnlyList<PackagedFile> files, ECDsa key)
    {
        var signature = key.SignData(Encoding.UTF8.GetBytes(text), HashAlgorithmName.SHA384, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var header = Encoding.UTF8.GetBytes(text + "signature " + Convert.ToBase64String(signature) + "\n");
        var length = new byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32LittleEndian(length, (uint)header.Length);
        return [.. s_magic, .. length, .. header, .. files.SelectMany(file => file.Content)];
    }
}
