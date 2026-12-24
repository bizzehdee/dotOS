#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;

namespace DotKernel.StorageSubsystem
{
    /// <summary>What a disk is divided by (#71).</summary>
    internal enum PartitionScheme : byte
    {
        /// <summary>Nothing known: an empty disk, or one of another kind.</summary>
        None,
        Gpt,

        /// <summary>GPT, from the copy at the disk's end: the one at its start is damaged.</summary>
        GptBackup,
        Mbr,

        /// <summary>A filesystem that has the whole disk.</summary>
        WholeDisk,

        /// <summary>A table that contradicts itself or the disk; none of it is used.</summary>
        Damaged,
    }

    /// <summary>
    /// Finds a disk's volumes (#71). The disk's bytes are untrusted: a table with anything wrong in it is refused whole, so that no
    /// volume leaves the disk or overlaps another.
    /// </summary>
    internal static class PartitionTable
    {
        private const int SignatureAt = 510;
        private const byte ProtectiveType = 0xEE;

        public static Status Read(IDiskLink disk, List<Volume> volumes, out PartitionScheme scheme)
        {
            volumes.Clear();
            scheme = PartitionScheme.None;
            var sector = new byte[disk.BlockBytes];
            var status = ReadBlocks(disk, 0, 1, sector);
            if (status != Status.Ok || !HasSignature(sector))
                return status;

            if (MbrTable.HasType(sector, ProtectiveType))
            {
                status = GptTable.Read(disk, volumes, out scheme);
            }
            else if (IsBootSector(sector))
            {
                scheme = PartitionScheme.WholeDisk;
                volumes.Add(new Volume(0, 0, disk.Blocks, string.Empty, string.Empty, string.Empty, false));
            }
            else
            {
                status = MbrTable.Read(disk, sector, volumes, out var isGood);
                scheme = isGood ? PartitionScheme.Mbr : PartitionScheme.Damaged;
            }

            if (status == Status.Ok && Overlap(volumes))
                scheme = PartitionScheme.Damaged;
            if (status != Status.Ok || scheme == PartitionScheme.Damaged)
                volumes.Clear();
            return status;
        }

        public static bool HasSignature(byte[] sector) => sector[SignatureAt] == 0x55 && sector[SignatureAt + 1] == 0xAA;

        /// <summary>Reads whole blocks, in as many requests as the disk needs.</summary>
        public static Status ReadBlocks(IDiskLink disk, ulong block, uint count, byte[] into)
        {
            for (uint done = 0; done < count;)
            {
                var piece = count - done < disk.MaxBlocks ? count - done : disk.MaxBlocks;
                var status = disk.Read(block + done, piece);
                if (status == Status.Ok)
                    status = disk.Take(0, into.AsSpan((int)(done * disk.BlockBytes), (int)(piece * disk.BlockBytes)));
                if (status != Status.Ok)
                    return status;
                done += piece;
            }

            return Status.Ok;
        }

        public static uint Read32(byte[] bytes, int at) => (uint)(bytes[at] | bytes[at + 1] << 8 | bytes[at + 2] << 16 | bytes[at + 3] << 24);

        public static ulong Read64(byte[] bytes, int at) => Read32(bytes, at) | (ulong)Read32(bytes, at + 4) << 32;

        // FAT, exFAT and NTFS start with a jump and describe themselves, where a partition table's sector has boot code or zeros.
        private static bool IsBootSector(byte[] sector)
        {
            const int name = 3;
            const int bytesPerSector = 11;
            const int sectorsPerCluster = 13;
            const int reservedSectors = 14;
            const int fats = 16;
            const int media = 21;
            if (!(sector[0] == 0xEB && sector[2] == 0x90) && sector[0] != 0xE9)
                return false;
            if (Starts(sector, name, "EXFAT   ") || Starts(sector, name, "NTFS    "))
                return true;
            var bytes = sector[bytesPerSector] | sector[bytesPerSector + 1] << 8;
            var cluster = sector[sectorsPerCluster];
            return bytes is 512 or 1024 or 2048 or 4096 && cluster != 0 && (cluster & (cluster - 1)) == 0
                && (sector[reservedSectors] | sector[reservedSectors + 1]) != 0 && sector[fats] is 1 or 2 && sector[media] >= 0xF0;
        }

        private static bool Starts(byte[] sector, int at, string text)
        {
            for (var i = 0; i < text.Length; i++)
            {
                if (sector[at + i] != text[i])
                    return false;
            }

            return true;
        }

        private static bool Overlap(List<Volume> volumes)
        {
            for (var i = 0; i < volumes.Count; i++)
            {
                for (var j = 0; j < i; j++)
                {
                    if (volumes[i].FirstBlock < volumes[j].FirstBlock + volumes[j].Blocks && volumes[j].FirstBlock < volumes[i].FirstBlock + volumes[i].Blocks)
                        return true;
                }
            }

            return false;
        }
    }
}
