#nullable enable
using System;

namespace DotKernel.FileSystemSubsystem
{
    /// <summary>What is on a volume (#75), from its first block, as the match keys that Device finds a driver with. The bytes are untrusted.</summary>
    internal static class VolumeFormat
    {
        /// <summary>As much of a volume as <see cref="Keys"/> looks at.</summary>
        public const int Bytes = 512;

        private const int Fat32TypeAt = 82;
        private const string Fat32Type = "FAT32   ";
        private const int ArchiveMagicAt = 257;
        private const string ArchiveMagic = "ustar\0" + "00";

        /// <summary>
        /// The match keys, one per line, the surest first; empty when there are none. The partition's type is for drivers of formats that
        /// this does not know.
        /// </summary>
        /// <param name="start">The volume's first bytes.</param>
        /// <param name="type">The partition's type, as <see cref="Interfaces.IStorage.NextVolume"/> gives it.</param>
        public static string Keys(ReadOnlySpan<byte> start, string type)
        {
            var keys = IsFat32(start) ? "fs:fat32\n" : IsArchive(start) ? "fs:ustar\n" : string.Empty;
            return type.Length == 0 ? keys : keys + "fs-type:" + type.ToLowerInvariant() + "\n";
        }

        // The header of a ustar archive's first member, as the initrd is one (#76).
        private static bool IsArchive(ReadOnlySpan<byte> start) => start.Length >= Bytes && Has(start, ArchiveMagicAt, ArchiveMagic);

        // A boot sector whose FAT size and root directory are where only FAT32 has them. The type's name alone proves nothing, says the
        // specification, so a driver looks closer; but every formatter writes it, and it tells FAT32 from the boot sectors of others.
        private static bool IsFat32(ReadOnlySpan<byte> start)
        {
            if (start.Length < Bytes || start[510] != 0x55 || start[511] != 0xAA || !Has(start, Fat32TypeAt, Fat32Type))
                return false;
            var rootEntries = start[17] | start[18] << 8;
            var smallFat = start[22] | start[23] << 8;
            return rootEntries == 0 && smallFat == 0;
        }

        private static bool Has(ReadOnlySpan<byte> start, int at, string text)
        {
            for (var i = 0; i < text.Length; i++)
            {
                if (start[at + i] != text[i])
                    return false;
            }

            return true;
        }
    }
}
