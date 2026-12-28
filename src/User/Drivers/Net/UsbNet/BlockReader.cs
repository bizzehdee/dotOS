#nullable enable
using System;

namespace DotKernel.Drivers.Net.UsbNet
{
    /// <summary>Finds the frames in a block from an NCM function (#87; NCM 1.0 §3, with 16-bit places). Everything in it is untrusted.</summary>
    internal ref struct BlockReader
    {
        private const uint HeaderSignature = 0x484D_434E;           // NCMH
        private const uint PlainSignature = 0x304D_434E;            // NCM0
        private const uint CrcSignature = 0x314D_434E;              // NCM1: each frame has its CRC behind it
        private const int HeaderBytes = 12;
        private const int TableHeadBytes = 8;
        private const int LeastTableBytes = 16;
        private const int EntryBytes = 4;
        private const int CrcBytes = 4;

        // Tables can lead in a circle, and name the same bytes again and again.
        private const int MostTables = 32;
        private const int MostFrames = 1024;

        private readonly ReadOnlySpan<byte> _block;
        private readonly int _length;
        private int _table;                                         // the next one; 0 when there is none
        private int _entry;
        private int _entriesEnd;
        private bool _hasCrc;
        private int _tables;
        private int _frames;

        public BlockReader(ReadOnlySpan<byte> block)
        {
            _entry = _entriesEnd = _tables = _frames = 0;
            _hasCrc = false;
            _block = block;
            _length = block.Length < HeaderBytes ? 0 : BlockLimits.Read16(block, 8);
            if (_length == 0)
                _length = block.Length;
            IsWrong = block.Length < HeaderBytes || BlockLimits.Read32(block, 0) != HeaderSignature || BlockLimits.Read16(block, 4) < HeaderBytes || _length > block.Length;
            _table = IsWrong ? 0 : BlockLimits.Read16(block, 10);
        }

        /// <summary>It breaks the rules: there is no more to be had from it.</summary>
        public bool IsWrong { get; private set; }

        public bool TryNext(out int at, out int length)
        {
            at = length = 0;
            while (!IsWrong)
            {
                if (_entry + EntryBytes > _entriesEnd)
                {
                    if (_table == 0)
                        return false;
                    BeginTable();
                    continue;
                }

                at = BlockLimits.Read16(_block, _entry);
                length = BlockLimits.Read16(_block, _entry + 2);
                _entry += EntryBytes;
                // The first without a frame ends the table.
                if (at == 0 || length == 0)
                {
                    _entry = _entriesEnd;
                    continue;
                }

                IsWrong = at < HeaderBytes || at + length > _length || ++_frames > MostFrames;
                length -= _hasCrc ? CrcBytes : 0;
                IsWrong |= length < NetBatch.EthernetHeaderBytes;
                return !IsWrong;
            }

            return false;
        }

        private void BeginTable()
        {
            var at = _table;
            IsWrong = at % EntryBytes != 0 || at < HeaderBytes || at + LeastTableBytes > _length || ++_tables > MostTables;
            if (IsWrong)
                return;
            var signature = BlockLimits.Read32(_block, at);
            var bytes = BlockLimits.Read16(_block, at + 4);
            IsWrong = signature is not (PlainSignature or CrcSignature) || bytes < LeastTableBytes || bytes % EntryBytes != 0 || at + bytes > _length;
            _hasCrc = signature == CrcSignature;
            _table = BlockLimits.Read16(_block, at + 6);
            _entry = at + TableHeadBytes;
            _entriesEnd = at + bytes;
        }
    }
}
