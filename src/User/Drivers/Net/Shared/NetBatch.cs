#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.Drivers.Net
{
    /// <summary>What is to be done to a frame that is sent, or was found of one that arrived.</summary>
    [Flags]
    internal enum NetFrameFlags : ushort
    {
        None = 0,

        /// <summary>The checksum of what is from <see cref="NetFrame.ChecksumStart"/> on is missing; its place has the one of the pseudo-header.</summary>
        NeedsChecksum = 1 << 0,

        /// <summary>The card found the TCP or UDP checksum right.</summary>
        ChecksumIsGood = 1 << 1,

        /// <summary>To be cut into segments of <see cref="NetFrame.SegmentBytes"/>.</summary>
        Segment4 = 1 << 2,
        Segment6 = 1 << 3,
    }

    /// <summary>A frame's entry in a batch.</summary>
    internal readonly struct NetFrame
    {
        public NetFrame(int length, NetFrameFlags flags = NetFrameFlags.None, int checksumStart = 0, int checksumOffset = 0, int segmentBytes = 0)
        {
            Length = length;
            Flags = flags;
            ChecksumStart = checksumStart;
            ChecksumOffset = checksumOffset;
            SegmentBytes = segmentBytes;
        }

        public int Length { get; }

        public NetFrameFlags Flags { get; }

        public int ChecksumStart { get; }

        /// <summary>From <see cref="ChecksumStart"/>.</summary>
        public int ChecksumOffset { get; }

        public int SegmentBytes { get; }
    }

    /// <summary>
    /// A batch of frames (#86) as both sides of an <see cref="INetDevice"/> write and read it. It begins with a table of
    /// <see cref="INetDevice.MaxFrames"/> entries, each with the frame's place (4 bytes) and length (4), and flags, start and place of the
    /// checksum and size of the segments (2 each), the low byte first; the frames are behind the table. The other side wrote it, so nothing in
    /// it is believed.
    /// </summary>
    internal sealed class NetBatch
    {
        public const int EthernetHeaderBytes = 14;

        private const int EntryBytes = 16;
        private const int TableBytes = INetDevice.MaxFrames * EntryBytes;

        private readonly PageBuffer _pages;
        private readonly byte[] _entry = new byte[EntryBytes];
        private int _end = TableBytes;

        private NetBatch(PageBuffer pages, int count)
        {
            _pages = pages;
            Count = count;
        }

        /// <summary>The frames in it.</summary>
        public int Count { get; private set; }

        public static NetBatch? Allocate(int pages, out Status status)
        {
            var made = PageBuffer.Allocate(pages, out status);
            return made == null ? null : new NetBatch(made, 0);
        }

        /// <summary>One that arrived with so many frames, which is this one's from now on whatever happens; null when it is none.</summary>
        public static NetBatch? Open(MemoryObject memory, uint frames, out Status status)
        {
            var pages = PageBuffer.Open(memory, out status);
            if (pages == null)
            {
                if (memory.IsValid)
                    memory.Close();
                return null;
            }

            if (pages.Length <= INetDevice.MaxBatchBytes && frames <= INetDevice.MaxFrames)
                return new NetBatch(pages, (int)frames);
            pages.Close();
            status = Status.InvalidArgument;
            return null;
        }

        /// <summary>To be filled again.</summary>
        public void Clear()
        {
            Count = 0;
            _end = TableBytes;
        }

        /// <summary>False when there is no room for it.</summary>
        public bool TryAdd(ReadOnlySpan<byte> bytes, NetFrame frame)
        {
            if (Count == INetDevice.MaxFrames || bytes.Length > _pages.Length - _end)
                return false;
            Put(0, 4, _end);
            Put(4, 4, bytes.Length);
            Put(8, 2, (int)frame.Flags);
            Put(10, 2, frame.ChecksumStart);
            Put(12, 2, frame.ChecksumOffset);
            Put(14, 2, frame.SegmentBytes);
            if (_pages.Write(_end, bytes) != Status.Ok || _pages.Write(Count * EntryBytes, _entry) != Status.Ok)
                return false;
            _end += bytes.Length;
            Count++;
            return true;
        }

        /// <summary>Copies a frame out; false when its entry is wrong, or it is longer than <paramref name="into"/>.</summary>
        public bool TryRead(int index, Span<byte> into, out NetFrame frame)
        {
            frame = default;
            if (index < 0 || index >= Count || _pages.Read(index * EntryBytes, _entry) != Status.Ok)
                return false;
            var at = Get(0, 4);
            var length = Get(4, 4);
            if (at < TableBytes || length < EthernetHeaderBytes || length > (uint)into.Length || at > (uint)_pages.Length || length > (uint)_pages.Length - at)
                return false;
            frame = new NetFrame((int)length, (NetFrameFlags)Get(8, 2), (int)Get(10, 2), (int)Get(12, 2), (int)Get(14, 2));
            return _pages.Read((int)at, into.Slice(0, (int)length)) == Status.Ok;
        }

        public MemoryObject Detach() => _pages.Detach();

        public void Close() => _pages.Close();

        private void Put(int at, int size, int value)
        {
            for (var i = 0; i < size; i++)
                _entry[at + i] = (byte)(value >> (8 * i));
        }

        private uint Get(int at, int size)
        {
            uint value = 0;
            for (var i = 0; i < size; i++)
                value |= (uint)_entry[at + i] << (8 * i);
            return value;
        }
    }
}
