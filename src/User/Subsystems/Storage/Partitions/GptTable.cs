#nullable enable
using System.Collections.Generic;
using System.Text;
using DotKernel.Abi;

namespace DotKernel.StorageSubsystem
{
    /// <summary>
    /// A GUID partition table (#71): a header at block 1 and a copy at the disk's end, each with a checksum of itself
    /// and of its entries. The copy is used when the first is damaged; neither is ever repaired here.
    /// </summary>
    internal static class GptTable
    {
        private const ulong PrimaryBlock = 1;

        // The header.
        private const string Signature = "EFI PART";
        private const uint Revision = 0x0001_0000;
        private const int RevisionAt = 8;
        private const int HeaderBytesAt = 12;
        private const int HeaderChecksumAt = 16;
        private const int OwnBlockAt = 24;
        private const int OtherBlockAt = 32;
        private const int FirstUsableAt = 40;
        private const int LastUsableAt = 48;
        private const int EntriesAt = 72;
        private const int EntryCountAt = 80;
        private const int EntryBytesAt = 84;
        private const int EntriesChecksumAt = 88;
        private const int LeastHeaderBytes = 92;

        // An entry.
        private const int UniqueAt = 16;
        private const int FirstBlockAt = 32;
        private const int LastBlockAt = 40;
        private const int AttributesAt = 48;
        private const int LabelAt = 56;
        private const int LabelLength = 36;
        private const int LeastEntryBytes = 128;
        private const int MostEntryBytes = 4096;

        // What partitioning tools make is 128 entries, 16 KiB.
        private const uint MostEntries = 1024;
        private const uint MostTableBytes = 256 * 1024;

        // Basic data (Windows, FAT, NTFS) gives this attribute a meaning.
        private const string BasicData = "EBD0A0A2-B9E5-4433-87C0-68B6B72699C7";
        private const int ReadOnlyBit = 60;

        public static Status Read(IDiskLink disk, List<Volume> volumes, out PartitionScheme scheme)
        {
            scheme = PartitionScheme.Gpt;
            var status = ReadCopy(disk, PrimaryBlock, volumes, out var isGood);
            if (status == Status.Ok && isGood)
                return status;
            // A block that cannot be read is a damaged copy as well; a disk that is gone is not.
            if (status != Status.Ok && status != Status.DeviceError)
                return status;
            status = ReadCopy(disk, disk.Blocks - 1, volumes, out isGood);
            scheme = isGood ? PartitionScheme.GptBackup : PartitionScheme.Damaged;
            return status;
        }

        private static Status ReadCopy(IDiskLink disk, ulong block, List<Volume> volumes, out bool isGood)
        {
            isGood = false;
            volumes.Clear();
            if (block >= disk.Blocks)
                return Status.Ok;
            var header = new byte[disk.BlockBytes];
            var status = PartitionTable.ReadBlocks(disk, block, 1, header);
            if (status != Status.Ok || !IsHeader(header, block))
                return status;

            var firstUsable = PartitionTable.Read64(header, FirstUsableAt);
            var lastUsable = PartitionTable.Read64(header, LastUsableAt);
            var other = PartitionTable.Read64(header, OtherBlockAt);
            var entries = PartitionTable.Read64(header, EntriesAt);
            var count = PartitionTable.Read32(header, EntryCountAt);
            var bytes = PartitionTable.Read32(header, EntryBytesAt);
            if (firstUsable > lastUsable || lastUsable >= disk.Blocks || other == block || Contains(block) || Contains(PrimaryBlock))
                return Status.Ok;
            if (bytes < LeastEntryBytes || bytes > MostEntryBytes || (bytes & (bytes - 1)) != 0 || count == 0 || count > MostEntries || count * bytes > MostTableBytes)
                return Status.Ok;
            var blocks = (count * bytes + disk.BlockBytes - 1) / disk.BlockBytes;
            // The entries are between the headers and the volumes, never among the volumes.
            if (entries <= PrimaryBlock || entries >= disk.Blocks || blocks > disk.Blocks - entries || (entries <= lastUsable && entries + blocks > firstUsable))
                return Status.Ok;

            var table = new byte[blocks * disk.BlockBytes];
            status = PartitionTable.ReadBlocks(disk, entries, blocks, table);
            if (status != Status.Ok || Crc32.Of(table, 0, (int)(count * bytes)) != PartitionTable.Read32(header, EntriesChecksumAt))
                return status;
            for (var i = 0; i < (int)count; i++)
            {
                var at = i * (int)bytes;
                if (IsEmpty(table, at))
                    continue;
                var first = PartitionTable.Read64(table, at + FirstBlockAt);
                var last = PartitionTable.Read64(table, at + LastBlockAt);
                if (first > last || first < firstUsable || last > lastUsable)
                    return Status.Ok;
                var type = Guid(table, at);
                var isReadOnly = type == BasicData && (PartitionTable.Read64(table, at + AttributesAt) >> ReadOnlyBit & 1) != 0;
                volumes.Add(new Volume(i + 1, first, last - first + 1, type, Guid(table, at + UniqueAt), Label(table, at + LabelAt), isReadOnly));
            }

            isGood = true;
            return Status.Ok;

            bool Contains(ulong place) => place >= firstUsable && place <= lastUsable;
        }

        private static bool IsHeader(byte[] header, ulong block)
        {
            for (var i = 0; i < Signature.Length; i++)
            {
                if (header[i] != Signature[i])
                    return false;
            }

            var bytes = PartitionTable.Read32(header, HeaderBytesAt);
            if (PartitionTable.Read32(header, RevisionAt) != Revision || bytes < LeastHeaderBytes || bytes > (uint)header.Length)
                return false;
            // The checksum is of the header with the checksum's own place empty.
            var checksum = PartitionTable.Read32(header, HeaderChecksumAt);
            for (var i = 0; i < 4; i++)
                header[HeaderChecksumAt + i] = 0;
            return Crc32.Of(header, 0, (int)bytes) == checksum && PartitionTable.Read64(header, OwnBlockAt) == block;
        }

        private static bool IsEmpty(byte[] table, int at) => PartitionTable.Read64(table, at) == 0 && PartitionTable.Read64(table, at + 8) == 0;

        // The first three groups are stored with their low byte first, the rest as written.
        private static string Guid(byte[] bytes, int at)
        {
            const string places = "3210-54-76-89-ABCDEF";
            var text = new StringBuilder();
            for (var i = 0; i < places.Length; i++)
            {
                var place = places[i];
                if (place == '-')
                    text.Append('-');
                else
                    Hex.Append(text, bytes[at + (place >= 'A' ? place - 'A' + 10 : place - '0')]);
            }

            return text.ToString();
        }

        private static string Label(byte[] bytes, int at)
        {
            var text = new StringBuilder();
            for (var i = 0; i < LabelLength; i++)
            {
                var c = (char)(bytes[at + 2 * i] | bytes[at + 2 * i + 1] << 8);
                if (c == 0)
                    break;
                // Not what could steer a terminal, nor half of a character.
                text.Append(c < ' ' || (c >= 0x7F && c < 0xA0) || (c >= 0xD800 && c < 0xE000) ? '?' : c);
            }

            return text.ToString();
        }
    }
}
