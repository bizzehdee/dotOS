#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Crypto;
using DotKernel.Subsystems;

namespace DotKernel.PackageSubsystem
{
    /// <summary>A package that a repository has: the newest of its name and kind.</summary>
    internal sealed class OfferedPackage
    {
        public OfferedPackage(string kind, string name, PackageVersion version, ulong length, string hash, string file)
        {
            Kind = kind;
            Name = name;
            Version = version;
            Length = length;
            Hash = hash;
            File = file;
        }

        public string Kind { get; }

        public string Name { get; }

        public PackageVersion Version { get; }

        /// <summary>Of the whole file.</summary>
        public ulong Length { get; }

        /// <summary>The SHA-384 of the package's text, which has those of its files. So it is over all of it.</summary>
        public string Hash { get; }

        /// <summary>Beside the index.</summary>
        public string File { get; }

        /// <summary>Whether <paramref name="header"/> is that package's, and not another that the same key signed.</summary>
        public bool Is(PackageHeader header) =>
            header.Kind == Kind && header.Name == Name && header.Version.CompareTo(Version) == 0 && Encodings.ToHex(Sha384.Hash(header.Text)) == Hash;
    }

    /// <summary>
    /// What a repository has (#92, docs/toolchain.md, "Repositories"), signed as a package's header is:
    /// <code>
    /// dotkernel-repository 1
    /// algorithm ecdsa-p384-sha384
    /// key (the fingerprint)
    /// name main
    /// number 7
    /// expires 1798761600
    /// package App greeter 1.0.0 (length) (SHA-384 of its text) greeter-1.0.0.dkpkg
    /// signature (Base64)
    /// </code>
    /// Pure: tested on the host.
    /// </summary>
    internal sealed class RepositoryIndex
    {
        public const int MaxTextBytes = 256 * 1024;
        public const int MaxPackages = 1024;

        /// <summary>The longest package in one.</summary>
        public const ulong MaxPackageBytes = 256 * 1024 * 1024;

        private const string FormatLine = "dotkernel-repository 1";
        private const int NumberDigits = 9;
        private const int TimeDigits = 11;
        private const int LengthDigits = 9;
        private const int FirstPackageLine = SignedText.FirstLine + 3;

        private RepositoryIndex(string name, ulong number, long expires)
        {
            Name = name;
            Number = number;
            Expires = expires;
        }

        /// <summary>The repository's own, whatever its address is.</summary>
        public string Name { get; }

        /// <summary>Higher in each one that is made.</summary>
        public ulong Number { get; }

        /// <summary>In seconds since 1970.</summary>
        public long Expires { get; }

        public List<OfferedPackage> Packages { get; } = new List<OfferedPackage>();

        /// <summary>Null when <paramref name="key"/> did not sign it or it says something wrong, and why.</summary>
        public static RepositoryIndex? Read(ReadOnlySpan<byte> text, P384PublicKey key, out string problem)
        {
            var lines = SignedText.Read(text, FormatLine, key, out problem);
            if (lines == null)
                return null;
            problem = "it lacks its name, number or date";
            if (lines.Length < FirstPackageLine || !SignedText.TryValue(lines[SignedText.FirstLine], "name ", out var name) || !FileNames.IsSafe(name)
                || !SignedText.TryValue(lines[SignedText.FirstLine + 1], "number ", out var numberText) || !Decimal.TryParse(numberText, NumberDigits, out var number)
                || !SignedText.TryValue(lines[SignedText.FirstLine + 2], "expires ", out var time) || !Decimal.TryParse(time, TimeDigits, out var expires))
                return null;
            problem = "it has too many packages";
            if (lines.Length - FirstPackageLine > MaxPackages)
                return null;
            var index = new RepositoryIndex(name, number, (long)expires);
            for (var i = FirstPackageLine; i < lines.Length; i++)
            {
                problem = "line " + (i + 1).ToString() + " names no package that it may have";
                if (!index.TryAdd(lines[i]))
                    return null;
            }

            problem = string.Empty;
            return index;
        }

        public OfferedPackage? Find(string kind, string name)
        {
            foreach (var each in Packages)
            {
                if (each.Kind == kind && each.Name == name)
                    return each;
            }

            return null;
        }

        private bool TryAdd(string line)
        {
            var parts = line.Split(' ');
            if (parts.Length != 7 || parts[0] != "package" || (parts[1] != PackageStore.Kind && parts[1] != DriverStore.Kind) || !FileNames.IsSafe(parts[2])
                || !PackageVersion.TryParse(parts[3], out var version) || !Decimal.TryParse(parts[4], LengthDigits, out var length) || length == 0
                || length > MaxPackageBytes || !SignedText.IsHash(parts[5]) || !FileNames.IsSafe(parts[6]))
                return false;
            var other = Find(parts[1], parts[2]);
            if (other != null && other.Version.CompareTo(version) >= 0)
                return true;
            if (other != null)
                Packages.Remove(other);
            Packages.Add(new OfferedPackage(parts[1], parts[2], version, length, parts[5], parts[6]));
            return true;
        }
    }
}
