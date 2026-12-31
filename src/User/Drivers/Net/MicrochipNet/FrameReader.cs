#nullable enable
using System;

namespace DotOS.Drivers.Net.MicrochipNet
{
    /// <summary>How a chip puts frames into a transfer (#134): each behind a head, and the next head at a multiple of four.</summary>
    internal readonly struct FrameLayout
    {
        public FrameLayout(int headBytes, int lengthShift, uint errorBit)
        {
            HeadBytes = headBytes;
            LengthShift = lengthShift;
            ErrorBit = errorBit;
        }

        /// <summary>With the two bytes at its end that put what is behind the Ethernet header at a multiple of four.</summary>
        public int HeadBytes { get; }

        /// <summary>Of the frame's length, 14 bits, in the head's first word.</summary>
        public int LengthShift { get; }

        /// <summary>In that word: the frame arrived damaged.</summary>
        public uint ErrorBit { get; }
    }

    /// <summary>Goes through the frames of a transfer. The chip's word for a length is not taken: what does not fit ends it.</summary>
    internal ref struct FrameReader
    {
        private const uint LengthMask = 0x3FFF;
        private const int ChecksumBytes = 4;
        private const int Alignment = 4;

        private readonly ReadOnlySpan<byte> _data;
        private readonly FrameLayout _layout;
        private int _at;

        public FrameReader(ReadOnlySpan<byte> data, FrameLayout layout)
        {
            _data = data;
            _layout = layout;
            _at = 0;
        }

        /// <summary>The next good frame, without its checksum.</summary>
        public bool TryNext(out ReadOnlySpan<byte> frame)
        {
            while (_at + _layout.HeadBytes <= _data.Length)
            {
                var head = Read32(_data, _at);
                var length = (int)(head >> _layout.LengthShift & LengthMask);
                var start = _at + _layout.HeadBytes;
                if (length > _data.Length - start || length < NetBatch.EthernetHeaderBytes + ChecksumBytes)
                    break;
                _at = (start + length + Alignment - 1) / Alignment * Alignment;
                if ((head & _layout.ErrorBit) != 0)
                    continue;
                frame = _data.Slice(start, length - ChecksumBytes);
                return true;
            }

            _at = _data.Length;
            frame = default;
            return false;
        }

        public static uint Read32(ReadOnlySpan<byte> from, int at) => (uint)(from[at] | from[at + 1] << 8 | from[at + 2] << 16) | (uint)from[at + 3] << 24;
    }
}
