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

        /// <summary>
        /// The match keys, one per line, the surest first; empty when there are none. The partition's type is for drivers of formats that
        /// this does not know.
        /// </summary>
        /// <param name="start">The volume's first bytes.</param>
        /// <param name="type">The partition's type, as <see cref="Interfaces.IStorage.NextVolume"/> gives it.</param>
        public static string Keys(ReadOnlySpan<byte> start, string type)
        {
            var keys = IsFat32(start) ? "fs:fat32\n" : string.Empty;
            return type.Length == 0 ? keys : keys + "fs-type:" + type.ToLowerInvariant() + "\n";
        }

        // A boot sector whose FAT size and root directory are where only FAT32 has them. The type's name alone proves nothing, says the
        // specification, so a driver looks closer; but every formatter writes it, and it tells FAT32 from the boot sectors of others.
        private static bool IsFat32(ReadOnlySpan<byte> start)
        {
            if (start.Length < Bytes || start[510] != 0x55 || start[511] != 0xAA)
                return false;
            for (var i = 0; i < Fat32Type.Length; i++)
            {
                if (start[Fat32TypeAt + i] != Fat32Type[i])
                    return false;
            }

            var rootEntries = start[17] | start[18] << 8;
            var smallFat = start[22] | start[23] << 8;
            return rootEntries == 0 && smallFat == 0;
        }
    }
}
