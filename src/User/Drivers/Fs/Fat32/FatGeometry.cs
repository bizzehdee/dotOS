#nullable enable
using System;

namespace DotKernel.Drivers.Fs.Fat32
{
    /// <summary>Where everything is on a FAT32 volume (#76), from its boot sector. Places are in bytes from the volume's start.</summary>
    internal sealed class FatGeometry
    {
        public const int BootBytes = 512;

        /// <summary>The first cluster there is; the two numbers before it are the FAT's own.</summary>
        public const uint FirstCluster = 2;

        private const uint MostClusters = 0x0FFF_FFF5;
        private const uint MostClusterBytes = 128 * 1024;
        private const uint NoMirroring = 0x80;
        private const uint ActiveFat = 0x0F;
        private const byte DirtyState = 1;                  // Linux's, beside the bit in the FAT

        private FatGeometry()
        {
        }

        public uint SectorBytes { get; private set; }

        public uint ClusterBytes { get; private set; }

        /// <summary>How many there are; their numbers start at <see cref="FirstCluster"/>.</summary>
        public uint Clusters { get; private set; }

        public uint RootCluster { get; private set; }

        /// <summary>The FAT that is read.</summary>
        public ulong FatAt { get; private set; }

        /// <summary>How far each FAT that is written lies behind the first that is.</summary>
        public ulong[] Copies { get; private set; } = new ulong[0];

        public ulong DataAt { get; private set; }

        /// <summary>0 when there is none.</summary>
        public ulong InfoAt { get; private set; }

        /// <summary>The label's 11 bytes in the boot sector, which the root directory's own overrides.</summary>
        public byte[] Label { get; } = new byte[FatName.ShortBytes];

        /// <summary>The boot sector says that it was not unmounted.</summary>
        public bool IsMarkedDirty { get; private set; }

        /// <summary>The bytes are untrusted: null unless every place they name is on the volume and none overlap.</summary>
        /// <param name="boot">The volume's first <see cref="BootBytes"/>.</param>
        /// <param name="volumeBytes">Its size.</param>
        /// <param name="blockBytes">What it can be written in; a sector must have whole ones.</param>
        public static FatGeometry? Read(ReadOnlySpan<byte> boot, ulong volumeBytes, uint blockBytes)
        {
            var sector = Le.Read16(boot, 11);
            uint perCluster = boot[13];
            var reserved = Le.Read16(boot, 14);
            uint fats = boot[16];
            ulong sectors = Le.Read32(boot, 32);
            ulong fatSectors = Le.Read32(boot, 36);
            var flags = Le.Read16(boot, 40);
            var version = Le.Read16(boot, 42);
            var root = Le.Read32(boot, 44);
            var info = Le.Read16(boot, 48);
            if (boot[510] != 0x55 || boot[511] != 0xAA)
                return null;
            // A FAT12 or FAT16 volume has entries in a root directory of its own, and its FAT's size in the older field.
            if (Le.Read16(boot, 17) != 0 || Le.Read16(boot, 22) != 0 || version != 0)
                return null;
            if (sector is < 512 or > 4096 || (sector & (sector - 1)) != 0 || sector < blockBytes || perCluster == 0 || (perCluster & (perCluster - 1)) != 0
                || sector * perCluster > MostClusterBytes)
                return null;
            if (sectors == 0)
                sectors = Le.Read16(boot, 19);
            if (reserved == 0 || fats is 0 or > 2 || fatSectors == 0 || sectors > volumeBytes / sector)
                return null;
            var dataSector = reserved + fats * fatSectors;
            if (dataSector >= sectors)
                return null;
            var clusters = (sectors - dataSector) / perCluster;
            if (clusters == 0 || clusters > MostClusters || (clusters + FirstCluster) * 4 > fatSectors * sector || root < FirstCluster || root - FirstCluster >= clusters)
                return null;

            var geometry = new FatGeometry
            {
                SectorBytes = sector,
                ClusterBytes = sector * perCluster,
                Clusters = (uint)clusters,
                RootCluster = root,
                FatAt = reserved * sector,
                DataAt = dataSector * sector,
                InfoAt = info != 0 && info < reserved ? info * sector : 0,
                IsMarkedDirty = (boot[65] & DirtyState) != 0,
            };
            if ((flags & NoMirroring) != 0)
            {
                if ((flags & ActiveFat) >= fats)
                    return null;
                geometry.FatAt += (flags & ActiveFat) * fatSectors * sector;
                fats = 1;
            }

            geometry.Copies = new ulong[(int)fats];
            for (var i = 1; i < (int)fats; i++)
                geometry.Copies[i] = (ulong)i * fatSectors * sector;
            // Only an extended boot signature says that there is a label.
            if (boot[66] == 0x29)
                boot.Slice(71, FatName.ShortBytes).CopyTo(geometry.Label);
            return geometry;
        }

        public bool IsCluster(uint number) => number >= FirstCluster && number - FirstCluster < Clusters;

        public ulong PlaceOf(uint cluster) => DataAt + (ulong)(cluster - FirstCluster) * ClusterBytes;
    }
}
