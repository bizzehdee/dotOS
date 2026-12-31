#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;

namespace DotOS.Drivers.Block.UsbStorage
{
    /// <summary>
    /// What a medium is known by when the machine wakes up (#109): how large it is, its first blocks, and those of each partition, which between them have the
    /// serial numbers that partitioning and formatting give out. A reader says nothing of a card that was swapped while it had no power.
    /// </summary>
    internal sealed class MediumMark
    {
        private const int StartBytes = 32 * 1024;
        private const int PartitionBytes = 4096;

        // The partition table of a PC's first sector.
        private const int TableAt = 446;
        private const int EntryBytes = 16;
        private const int Entries = 4;
        private const int TypeAt = 4;
        private const int FirstSectorAt = 8;
        private const int SignatureAt = 510;

        // The table that newer disks have instead.
        private const ulong GuidSignature = 0x5452_4150_2049_4645;      // "EFI PART"
        private const int GuidHeaderBytes = 92;
        private const int GuidTableAt = 72;
        private const int GuidCountAt = 80;
        private const int GuidSizeAt = 84;
        private const int GuidEntryBytes = 128;
        private const int GuidFirstAt = 32;

        private readonly ulong _blocks;
        private readonly uint _blockBytes;
        private readonly List<ulong> _places = new List<ulong>();
        private readonly List<byte[]> _contents = new List<byte[]>();

        private MediumMark(ulong blocks, uint blockBytes)
        {
            _blocks = blocks;
            _blockBytes = blockBytes;
        }

        /// <summary>Null when it cannot be read.</summary>
        public static MediumMark? Of(ScsiUnit unit, ulong blocks, uint blockBytes)
        {
            var mark = new MediumMark(blocks, blockBytes);
            if (!mark.Add(unit, 0, StartBytes))
                return null;
            var first = mark._contents[0];
            if (first.Length < SignatureAt + 2 || first[SignatureAt] != 0x55 || first[SignatureAt + 1] != 0xAA)
                return mark;
            for (var i = 0; i < Entries; i++)
            {
                var at = TableAt + i * EntryBytes;
                if (first[at + TypeAt] != 0 && !mark.AddPartition(unit, ReadLow(first, at + FirstSectorAt, 4)))
                    return null;
            }

            return mark.AddGuidPartitions(unit, first) ? mark : null;
        }

        // Those of a GUID partition table, as far as it is in the first blocks (UEFI 2.10 §5.3): one that is formatted anew keeps its number there.
        private bool AddGuidPartitions(ScsiUnit unit, byte[] first)
        {
            var header = (int)_blockBytes;
            if (first.Length < header + GuidHeaderBytes || ReadLow(first, header, 8) != GuidSignature)
                return true;
            var table = ReadLow(first, header + GuidTableAt, 8);
            var count = ReadLow(first, header + GuidCountAt, 4);
            var size = ReadLow(first, header + GuidSizeAt, 4);
            if (table > (ulong)first.Length / _blockBytes || size < GuidEntryBytes || size > (ulong)first.Length)
                return true;
            var at = table * _blockBytes;
            for (var i = 0UL; i < count && at + size <= (ulong)first.Length; i++, at += size)
            {
                var isUsed = (ReadLow(first, (int)at, 8) | ReadLow(first, (int)at + 8, 8)) != 0;
                if (isUsed && !AddPartition(unit, ReadLow(first, (int)at + GuidFirstAt, 8)))
                    return false;
            }

            return true;
        }

        private bool AddPartition(ScsiUnit unit, ulong start) => start == 0 || start >= _blocks || Add(unit, start, PartitionBytes);

        private static ulong ReadLow(byte[] from, int at, int bytes)
        {
            var value = 0UL;
            for (var i = bytes - 1; i >= 0; i--)
                value = value << 8 | from[at + i];
            return value;
        }

        public bool IsOn(ScsiUnit unit)
        {
            if (unit.Measure(out var blocks, out var blockBytes) != Status.Ok || blocks != _blocks || blockBytes != _blockBytes)
                return false;
            for (var i = 0; i < _places.Count; i++)
            {
                if (!TryRead(unit, _places[i], _contents[i].Length, out var now) || !now.AsSpan().SequenceEqual(_contents[i]))
                    return false;
            }

            return true;
        }

        private bool Add(ScsiUnit unit, ulong block, int bytes)
        {
            var left = _blocks - block;
            var most = (ulong)bytes / _blockBytes;
            if (!TryRead(unit, block, (int)((left < most ? left : most) * _blockBytes), out var content))
                return false;
            _places.Add(block);
            _contents.Add(content);
            return true;
        }

        private bool TryRead(ScsiUnit unit, ulong block, int bytes, out byte[] content)
        {
            content = new byte[bytes];
            return unit.Read(block, (uint)bytes / _blockBytes, content, static () => false) == Status.Ok;
        }
    }
}
