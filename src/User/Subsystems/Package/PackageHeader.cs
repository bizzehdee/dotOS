#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Crypto;
using DotKernel.Subsystems;

namespace DotKernel.PackageSubsystem
{
    /// <summary>One file of a package: for one architecture or, as <see cref="PackageHeader.AnyArchitecture"/>, for all.</summary>
    internal sealed class PackageFile
    {
        public PackageFile(string architecture, ulong length, string hash, string path, ulong offset)
        {
            Architecture = architecture;
            Length = length;
            Hash = hash;
            Path = path;
            Offset = offset;
        }

        public string Architecture { get; }

        public ulong Length { get; }

        /// <summary>Its SHA-384, in small hexadecimal digits.</summary>
        public string Hash { get; }

        public string Path { get; }

        /// <summary>From the end of the header.</summary>
        public ulong Offset { get; }
    }

    /// <summary>
    /// What a <c>.dkpkg</c> file (#78, docs/toolchain.md, "Packages") begins with: <see cref="Magic"/>, the length of the text that follows as four
    /// bytes, the lowest first, and that text. After it come the files' contents, in the order of their lines, and nothing else:
    /// <code>
    /// dotkernel-package 1
    /// algorithm ecdsa-p384-sha384
    /// key (the fingerprint)
    /// kind App
    /// name greeter
    /// version 1.0.0
    /// file x64 (length) (SHA-384) program.tar
    /// file any (length) (SHA-384) resources/words.txt
    /// signature (Base64)
    /// </code>
    /// The signature is over every byte of the text before its own line, so through the hashes over the whole package. Nothing else of the text is
    /// looked at until it holds. Pure: tested on the host.
    /// </summary>
    internal sealed class PackageHeader
    {
        /// <summary>The magic and the text's length.</summary>
        public const int PrefixBytes = 12;

        public const int MaxTextBytes = 64 * 1024;
        public const ulong MaxFileBytes = 64 * 1024 * 1024;
        public const string AnyArchitecture = "any";

        /// <summary>An architecture's program: a ustar archive with the ELF, its manifest and its signature record, as in the initrd.</summary>
        public const string ProgramPath = "program.tar";

        private const string FormatLine = "dotkernel-package 1";
        private const string AlgorithmLine = "algorithm ecdsa-p384-sha384";
        private const string SignatureStart = "signature ";
        private const int FirstFileLine = 6;
        private const int MaxFiles = 256;
        private const int MaxPathLength = 128;
        private const int MaxLengthDigits = 9;

        // "DKPKG1", a new line and a zero.
        private static readonly byte[] s_magic = { 0x44, 0x4B, 0x50, 0x4B, 0x47, 0x31, 0x0A, 0x00 };

        private PackageHeader(string kind, string name, PackageVersion version)
        {
            Kind = kind;
            Name = name;
            Version = version;
        }

        public string Kind { get; }

        public string Name { get; }

        public PackageVersion Version { get; }

        public List<PackageFile> Files { get; } = new List<PackageFile>();

        /// <summary>The text itself, as it was signed.</summary>
        public byte[] Text { get; private set; } = Array.Empty<byte>();

        /// <summary>How much follows the text.</summary>
        public ulong ContentBytes { get; private set; }

        /// <summary>The text's length, from a package's first <see cref="PrefixBytes"/>; false when it is not a package.</summary>
        public static bool TryReadPrefix(ReadOnlySpan<byte> prefix, out int textBytes)
        {
            textBytes = 0;
            if (prefix.Length != PrefixBytes)
                return false;
            for (var i = 0; i < s_magic.Length; i++)
            {
                if (prefix[i] != s_magic[i])
                    return false;
            }

            var length = 0U;
            for (var i = PrefixBytes - 1; i >= s_magic.Length; i--)
                length = length << 8 | prefix[i];
            if (length == 0 || length > MaxTextBytes)
                return false;
            textBytes = (int)length;
            return true;
        }

        /// <summary>The header when <paramref name="key"/> signed it and it says nothing wrong; otherwise null, and why.</summary>
        public static PackageHeader? Read(ReadOnlySpan<byte> text, P384PublicKey key, out string problem)
        {
            var signed = SignedBytes(text);
            if (signed == 0)
                return Refuse("it has no signature", out problem);
            var signature = Encodings.FromBase64(Readable(text.Slice(signed + SignatureStart.Length, text.Length - 1 - signed - SignatureStart.Length)));
            if (signature == null || signature.Length != P384.SignatureBytes)
                return Refuse("its signature is not 96 bytes of Base64", out problem);
            var start = FormatLine + "\n" + AlgorithmLine + "\n";
            if (!StartsWith(text, start))
                return Refuse("its format or algorithm is not one that this system knows", out problem);
            if (!StartsWith(text.Slice(start.Length), "key " + key.Fingerprint + "\n"))
                return Refuse("it is signed with another key", out problem);
            if (!key.Verifies(text.Slice(0, signed), signature))
                return Refuse("its signature does not verify", out problem);

            var lines = Readable(text.Slice(0, signed - 1)).Split('\n');
            if (lines.Length <= FirstFileLine || !TryValue(lines[3], "kind ", out var kind) || !TryValue(lines[4], "name ", out var name)
                || !TryValue(lines[5], "version ", out var versionText))
                return Refuse("it lacks its kind, name, version or files", out problem);
            if (!FileNames.IsSafe(name))
                return Refuse("its name may not be '" + name + "'", out problem);
            if (!PackageVersion.TryParse(versionText, out var version))
                return Refuse("its version is not three numbers", out problem);
            var header = new PackageHeader(kind, name, version);
            if (lines.Length - FirstFileLine > MaxFiles)
                return Refuse("it has too many files", out problem);
            for (var i = FirstFileLine; i < lines.Length; i++)
            {
                if (!header.TryAdd(lines[i]))
                    return Refuse("line " + (i + 1).ToString() + " names no file that it may have", out problem);
            }

            header.Text = text.ToArray();
            problem = string.Empty;
            return header;
        }

        /// <summary>The file at <paramref name="path"/> for <paramref name="architecture"/>, or null.</summary>
        public PackageFile? Find(string architecture, string path)
        {
            foreach (var file in Files)
            {
                if (file.Path == path && (file.Architecture == architecture || file.Architecture == AnyArchitecture))
                    return file;
            }

            return null;
        }

        private static PackageHeader? Refuse(string why, out string problem)
        {
            problem = why;
            return null;
        }

        private bool TryAdd(string line)
        {
            var parts = line.Split(' ');
            if (parts.Length != 5 || parts[0] != "file" || !IsArchitecture(parts[1]) || !Decimal.TryParse(parts[2], MaxLengthDigits, out var length)
                || length > MaxFileBytes || !IsHash(parts[3]) || !IsPath(parts[4]))
                return false;
            // No two that one system would unpack to one place, or one below the other.
            foreach (var other in Files)
            {
                var isTogether = other.Architecture == parts[1] || other.Architecture == AnyArchitecture || parts[1] == AnyArchitecture;
                if (isTogether && (other.Path == parts[4] || other.Path.StartsWith(parts[4] + "/") || parts[4].StartsWith(other.Path + "/")))
                    return false;
            }

            Files.Add(new PackageFile(parts[1], length, parts[3], parts[4], ContentBytes));
            ContentBytes += length;
            return true;
        }

        private static bool IsArchitecture(string text) => text == AnyArchitecture || text == "x64" || text == "arm64" || text == "riscv64";

        private static bool IsHash(string text)
        {
            if (text.Length != 2 * Sha384.HashBytes)
                return false;
            for (var i = 0; i < text.Length; i++)
            {
                if (!((text[i] >= '0' && text[i] <= '9') || (text[i] >= 'a' && text[i] <= 'f')))
                    return false;
            }

            return true;
        }

        // Relative, and never upwards: a safe name does not begin with a dot.
        private static bool IsPath(string text)
        {
            if (text.Length > MaxPathLength)
                return false;
            foreach (var name in text.Split('/'))
            {
                if (!FileNames.IsSafe(name))
                    return false;
            }

            return true;
        }

        // How much is before the signature's line, which is the last and has its end; 0 when there is no such line.
        private static int SignedBytes(ReadOnlySpan<byte> text)
        {
            if (text.Length == 0 || text[text.Length - 1] != '\n')
                return 0;
            var start = text.Length - 1;
            while (start > 0 && text[start - 1] != '\n')
                start--;
            return StartsWith(text.Slice(start), SignatureStart) ? start : 0;
        }

        private static bool StartsWith(ReadOnlySpan<byte> text, string start)
        {
            if (text.Length < start.Length)
                return false;
            for (var i = 0; i < start.Length; i++)
            {
                if (text[i] != start[i])
                    return false;
            }

            return true;
        }

        private static bool TryValue(string line, string start, out string value)
        {
            var isThere = line.StartsWith(start) && line.Length > start.Length;
            value = isThere ? line.Substring(start.Length) : string.Empty;
            return isThere;
        }

        // What is not printable ASCII becomes something that no field may have.
        private static string Readable(ReadOnlySpan<byte> bytes)
        {
            var chars = new char[bytes.Length];
            for (var i = 0; i < bytes.Length; i++)
                chars[i] = bytes[i] == '\n' || (bytes[i] >= 0x20 && bytes[i] < 0x7F) ? (char)bytes[i] : '?';
            return new string(chars);
        }
    }
}
