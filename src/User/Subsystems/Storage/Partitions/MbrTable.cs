#nullable enable
using System.Collections.Generic;
using System.Text;
using DotKernel.Abi;

namespace DotKernel.StorageSubsystem
{
    /// <summary>
    /// A master boot record's table (#71): four entries, one of which can be an extended partition with a chain of logical ones.
    /// Places are counted in the disk's blocks. For data disks only; nothing boots from one but the Raspberry Pi's own ROM.
    /// </summary>
    internal static class MbrTable
    {
        private const int DiskSignatureAt = 440;
        private const int EntriesAt = 446;
        private const int EntryBytes = 16;
        private const int Entries = 4;
        private const int TypeAt = 4;
        private const int FirstBlockAt = 8;
        private const int BlocksAt = 12;
        private const byte Bootable = 0x80;
        private const int FirstLogical = 5;
        private const int MostLogical = 60;

        public static bool HasType(byte[] sector, byte type)
        {
            for (var i = 0; i < Entries; i++)
            {
                if (sector[EntriesAt + i * EntryBytes + TypeAt] == type)
                    return true;
            }

            return false;
        }

        /// <param name="disk">The disk.</param>
        /// <param name="sector">Its block 0.</param>
        /// <param name="volumes">Gets what the table names.</param>
        /// <param name="isGood">False for a table that contradicts itself or the disk.</param>
        public static Status Read(IDiskLink disk, byte[] sector, List<Volume> volumes, out bool isGood)
        {
            isGood = false;
            var signature = PartitionTable.Read32(sector, DiskSignatureAt);
            ulong extendedAt = 0;
            ulong extendedBlocks = 0;
            for (var i = 0; i < Entries; i++)
            {
                if (!TryEntry(sector, i, out var type, out var first, out var blocks))
                    return Status.Ok;
                if (blocks == 0)
                    continue;
                if (first == 0 || first + blocks > disk.Blocks)
                    return Status.Ok;
                if (!IsExtended(type))
                {
                    volumes.Add(Make(i + 1, first, blocks, type, signature));
                    continue;
                }

                if (extendedBlocks != 0)
                    return Status.Ok;
                extendedAt = first;
                extendedBlocks = blocks;
            }

            // No primary volume shares blocks with the extended partition, in which the logical ones are.
            foreach (var volume in volumes)
            {
                if (extendedBlocks != 0 && volume.FirstBlock < extendedAt + extendedBlocks && extendedAt < volume.FirstBlock + volume.Blocks)
                    return Status.Ok;
            }

            return extendedBlocks == 0 ? Good(out isGood) : ReadLogical(disk, extendedAt, extendedAt + extendedBlocks, signature, volumes, out isGood);
        }

        // Each link has a table of its own: a volume, counted from the link, and the next link, counted from the first.
        private static Status ReadLogical(IDiskLink disk, ulong start, ulong end, uint signature, List<Volume> volumes, out bool isGood)
        {
            isGood = false;
            var sector = new byte[disk.BlockBytes];
            var link = start;
            for (var number = FirstLogical; number < FirstLogical + MostLogical; number++)
            {
                var status = PartitionTable.ReadBlocks(disk, link, 1, sector);
                if (status != Status.Ok || !PartitionTable.HasSignature(sector) || !TryEntry(sector, 0, out var type, out var first, out var blocks)
                    || !TryEntry(sector, 1, out var nextType, out var next, out var nextBlocks))
                    return status;
                if (blocks != 0)
                {
                    if (first == 0 || IsExtended(type) || link + first + blocks > end)
                        return Status.Ok;
                    volumes.Add(Make(number, link + first, blocks, type, signature));
                }

                if (nextBlocks == 0)
                    return Good(out isGood);
                // Always forward, so the chain ends; and past this volume, so that no link lies in one.
                var following = start + next;
                if (!IsExtended(nextType) || following >= end || following <= link || (blocks != 0 && following < link + first + blocks))
                    return Status.Ok;
                link = following;
            }

            return Status.Ok;
        }

        private static Status Good(out bool isGood)
        {
            isGood = true;
            return Status.Ok;
        }

        // False for bytes that are no entry. An unused one has 0 blocks.
        private static bool TryEntry(byte[] sector, int index, out byte type, out ulong first, out ulong blocks)
        {
            var at = EntriesAt + index * EntryBytes;
            type = sector[at + TypeAt];
            first = PartitionTable.Read32(sector, at + FirstBlockAt);
            blocks = type == 0 ? 0 : PartitionTable.Read32(sector, at + BlocksAt);
            return sector[at] is 0 or Bootable;
        }

        private static bool IsExtended(byte type) => type is 0x05 or 0x0F or 0x85;

        private static Volume Make(int number, ulong first, ulong blocks, byte type, uint signature)
        {
            var kind = new StringBuilder();
            Hex.Append(kind, type);
            var id = new StringBuilder();
            if (signature != 0)
            {
                for (var shift = 24; shift >= 0; shift -= 8)
                    Hex.Append(id, (byte)(signature >> shift));
                id.Append('-');
                Hex.Append(id, (byte)number);
            }

            return new Volume(number, first, blocks, kind.ToString(), id.ToString(), string.Empty, false);
        }
    }
}
