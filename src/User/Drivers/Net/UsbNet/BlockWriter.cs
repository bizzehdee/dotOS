#nullable enable
using System;

namespace DotKernel.Drivers.Net.UsbNet
{
    /// <summary>Puts frames into a block for an NCM function (#87; NCM 1.0 §3, with 16-bit places): a header, the frames, and the table of them.</summary>
    internal sealed class BlockWriter
    {
        public const int MostBytes = 16 * 1024;

        private const uint HeaderSignature = 0x484D_434E;           // NCMH
        private const uint TableSignature = 0x304D_434E;            // NCM0: frames without their CRC
        private const int HeaderBytes = 12;
        private const int TableHeadBytes = 8;
        private const int EntryBytes = 4;
        private const int Filling = 4;
        private const int MostFrames = 32;

        private readonly BlockLimits _limits;
        private readonly int _most;
        private readonly int _mostFrames;
        private readonly byte[] _block;
        private readonly int[] _places = new int[MostFrames];
        private readonly int[] _lengths = new int[MostFrames];
        private int _end = HeaderBytes;
        private ushort _sequence;

        public BlockWriter(BlockLimits limits)
        {
            _limits = limits;
            _most = limits.MostOut < MostBytes ? (int)limits.MostOut : MostBytes;
            _mostFrames = limits.MostFrames == 0 || limits.MostFrames > MostFrames ? MostFrames : limits.MostFrames;
            _block = new byte[_most];
        }

        public int Count { get; private set; }

        /// <summary>Whether one more of so many bytes fits.</summary>
        public bool HasRoom(int bytes) =>
            Count < _mostFrames && TableAt(PlaceFor(_end) + bytes) + TableHeadBytes + ((Count + 2) * EntryBytes) + Filling <= _most;

        /// <summary>There is room for it.</summary>
        public void Add(ReadOnlySpan<byte> frame)
        {
            var place = PlaceFor(_end);
            _block.AsSpan(_end, place - _end).Clear();
            frame.CopyTo(_block.AsSpan(place));
            _places[Count] = place;
            _lengths[Count++] = frame.Length;
            _end = place + frame.Length;
        }

        /// <summary>The block, until something is added to the next. It ends with a packet that is not full, which is how the function knows that it has ended (§3.2.1).</summary>
        public ReadOnlySpan<byte> Finish(int packetBytes)
        {
            var table = TableAt(_end);
            _block.AsSpan(_end, table - _end).Clear();
            var bytes = TableHeadBytes + ((Count + 1) * EntryBytes);
            Write32(table, TableSignature);
            Write16(table + 4, bytes);
            Write16(table + 6, 0);
            for (var i = 0; i < Count; i++)
            {
                Write16(table + TableHeadBytes + (i * EntryBytes), _places[i]);
                Write16(table + TableHeadBytes + (i * EntryBytes) + 2, _lengths[i]);
            }

            var length = table + bytes;
            Write32(length - EntryBytes, 0);
            if (length % packetBytes == 0)
            {
                Write32(length, 0);
                length += Filling;
            }

            Write32(0, HeaderSignature);
            Write16(4, HeaderBytes);
            Write16(6, _sequence++);
            Write16(8, length);
            Write16(10, table);
            Count = 0;
            _end = HeaderBytes;
            return _block.AsSpan(0, length);
        }

        private int PlaceFor(int at)
        {
            var behind = (at + NetBatch.EthernetHeaderBytes) % _limits.Divisor;
            return at + ((_limits.Remainder - behind + _limits.Divisor) % _limits.Divisor);
        }

        private int TableAt(int at) => (at + _limits.TableAlignment - 1) / _limits.TableAlignment * _limits.TableAlignment;

        private void Write16(int at, int value)
        {
            _block[at] = (byte)value;
            _block[at + 1] = (byte)(value >> 8);
        }

        private void Write32(int at, uint value)
        {
            Write16(at, (int)(value & 0xFFFF));
            Write16(at + 2, (int)(value >> 16));
        }
    }
}
