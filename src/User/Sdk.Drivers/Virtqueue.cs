#nullable enable
using System;
using System.Threading;
using DotKernel.Abi;

namespace DotKernel.Drivers
{
    /// <summary>One piece of a request on a <see cref="Virtqueue"/>: memory at a bus address the device reads, or writes.</summary>
    public readonly struct VirtqueueSegment
    {
        public VirtqueueSegment(ulong address, uint length, bool deviceWrites)
        {
            Address = address;
            Length = length;
            DeviceWrites = deviceWrites;
        }

        public ulong Address { get; }

        public uint Length { get; }

        public bool DeviceWrites { get; }
    }

    /// <summary>
    /// A split virtqueue (#61; VIRTIO 1.2 §2.7) in one <see cref="DmaBuffer"/>: the driver adds requests, publishes them,
    /// and takes them back once the device has used them, in any order. No indirect descriptors and no event index. Not thread-safe: its
    /// driver holds one lock around it.
    /// </summary>
    /// <remarks>
    /// The device is not trusted: descriptors are never read back from the shared memory, and a used entry that names no
    /// request in flight, claims more than its writable length, or an index that ran past what was published marks the
    /// queue <see cref="IsBroken"/>, after which it gives nothing more.
    /// </remarks>
    public sealed class Virtqueue
    {
        /// <summary>The largest queue the format allows (§2.7).</summary>
        public const int MaxSize = 32768;

        private const int DescriptorBytes = 16;
        private const int UsedElementBytes = 8;
        private const int RingHeaderBytes = 4;
        private const int UsedAlignment = 128;          // a cache line of its own at least, where DMA is not coherent
        private const int IndexOffset = 2;
        private const ushort DescriptorNext = 1;
        private const ushort DescriptorDeviceWrites = 2;
        private const ushort UsedNoNotify = 1;
        private const int None = -1;

        private readonly DmaBuffer _memory;
        private readonly int _availableAt;
        private readonly int _usedAt;

        // The driver's own record, which the device cannot reach: each descriptor's successor in its chain or the free list,
        // and, for the head of a request, how many descriptors it has, how much the device may write, and whether the
        // device has been shown it and not given it back.
        private readonly int[] _next;
        private readonly int[] _chain;
        private readonly ulong[] _writable;
        private readonly bool[] _shown;
        private readonly int[] _unshown;
        private int _unshownCount;
        private int _free;
        private int _freeCount;
        private ushort _added;
        private ushort _published;
        private ushort _taken;

        /// <summary>
        /// A queue of <paramref name="size"/> descriptors (a power of 2) in <paramref name="memory"/>;
        /// <see cref="Status.InvalidArgument"/> for another size, or memory shorter than <see cref="BytesFor"/>.
        /// </summary>
        public static Status Create(DmaBuffer memory, int size, out Virtqueue? queue)
        {
            queue = IsValidSize(size) && memory.Length >= BytesFor(size) ? new Virtqueue(memory, size) : null;
            return queue == null ? Status.InvalidArgument : Status.Ok;
        }

        private Virtqueue(DmaBuffer memory, int size)
        {
            _memory = memory;
            Size = size;
            _availableAt = size * DescriptorBytes;
            _usedAt = UsedOffset(size);
            _next = new int[size];
            _chain = new int[size];
            _writable = new ulong[size];
            _shown = new bool[size];
            _unshown = new int[size];
            for (var i = 0; i < size; i++)
                _next[i] = i + 1 < size ? i + 1 : None;
            _freeCount = size;
            memory.Span.Slice(0, BytesFor(size)).Clear();
            memory.SyncForDevice(0, BytesFor(size));
        }

        public int Size { get; }

        /// <summary>Descriptors no request is using.</summary>
        public int Free => _freeCount;

        /// <summary>The device broke the queue's rules: nothing it says is believed any more; reset it.</summary>
        public bool IsBroken { get; private set; }

        /// <summary>The bus addresses of the descriptor table, the available ring and the used ring, for the transport.</summary>
        public ulong DescriptorAddress => _memory.PhysicalAddress;

        public ulong AvailableAddress => _memory.PhysicalAddress + (ulong)_availableAt;

        public ulong UsedAddress => _memory.PhysicalAddress + (ulong)_usedAt;

        public static bool IsValidSize(int size) => size > 0 && size <= MaxSize && (size & (size - 1)) == 0;

        /// <summary>The bytes a queue of <paramref name="size"/> takes: table, available ring, and the used ring on a cache line of its own.</summary>
        public static int BytesFor(int size) => UsedOffset(size) + RingHeaderBytes + size * UsedElementBytes + 2;

        // Table 16N, then flags, index, N entries and the event word: 6 + 2N (§2.7).
        private static int UsedOffset(int size) =>
            (size * DescriptorBytes + RingHeaderBytes + size * 2 + 2 + UsedAlignment - 1) & ~(UsedAlignment - 1);

        /// <summary>
        /// Adds one request, which the device sees at the next <see cref="Publish"/>. <paramref name="request"/> names it until
        /// <see cref="TryTake"/> gives it back. Segments the device reads come first (§2.7.4.2).
        /// <see cref="Status.WouldBlock"/> while too few descriptors are free.
        /// </summary>
        public Status Add(ReadOnlySpan<VirtqueueSegment> segments, out int request)
        {
            request = None;
            if (IsBroken)
                return Status.InvalidHandle;
            if (segments.Length == 0 || segments.Length > Size)
                return Status.InvalidArgument;
            ulong writable = 0;
            ulong total = 0;
            var writing = false;
            for (var i = 0; i < segments.Length; i++)
            {
                if (segments[i].Length == 0 || (writing && !segments[i].DeviceWrites))
                    return Status.InvalidArgument;
                writing |= segments[i].DeviceWrites;
                total += segments[i].Length;
                if (segments[i].DeviceWrites)
                    writable += segments[i].Length;
            }

            if (total > uint.MaxValue)
                return Status.InvalidArgument;
            if (segments.Length > _freeCount)
                return Status.WouldBlock;

            var head = _free;
            var at = head;
            for (var i = 0; i < segments.Length; i++)
            {
                var last = i == segments.Length - 1;
                var following = _next[at];
                var flags = (segments[i].DeviceWrites ? DescriptorDeviceWrites : 0) | (last ? 0 : DescriptorNext);
                var descriptor = at * DescriptorBytes;
                _memory.Write64(descriptor, segments[i].Address);
                _memory.Write32(descriptor + 8, segments[i].Length);
                _memory.Write16(descriptor + 12, (ushort)flags);
                _memory.Write16(descriptor + 14, (ushort)(last ? 0 : following));
                if (last)
                {
                    _next[at] = None;
                    _free = following;
                }

                at = following;
            }

            _freeCount -= segments.Length;
            _chain[head] = segments.Length;
            _writable[head] = writable;
            _unshown[_unshownCount++] = head;
            _memory.Write16(_availableAt + RingHeaderBytes + (_added & (Size - 1)) * 2, (ushort)head);
            _added++;
            request = head;
            return Status.Ok;
        }

        /// <summary>Shows the device every request added so far; true when it must then be notified (§2.7.13).</summary>
        public bool Publish()
        {
            if (IsBroken || _published == _added)
                return false;
            _memory.SyncForDevice(0, _usedAt);
            Interlocked.MemoryBarrier();        // the descriptors and ring entries before the index that covers them
            _memory.Write16(_availableAt + IndexOffset, _added);
            _published = _added;
            for (var i = 0; i < _unshownCount; i++)
                _shown[_unshown[i]] = true;
            _unshownCount = 0;
            _memory.SyncForDevice(_availableAt, RingHeaderBytes);
            Interlocked.MemoryBarrier();        // the index before the device's flag is read
            _memory.SyncForCpu(_usedAt, RingHeaderBytes);
            return (_memory.Read16(_usedAt) & UsedNoNotify) == 0;
        }

        /// <summary>
        /// The next request the device has finished, and how many bytes it says it wrote; false when there is none, or the
        /// queue <see cref="IsBroken"/>. The request's descriptors are free again.
        /// </summary>
        public bool TryTake(out int request, out uint written)
        {
            request = None;
            written = 0;
            if (IsBroken)
                return false;
            _memory.SyncForCpu(_usedAt, RingHeaderBytes);
            var waiting = (ushort)(_memory.Read16(_usedAt + IndexOffset) - _taken);
            if (waiting == 0)
                return false;
            // It can have finished no more than it was shown and has not given back.
            if (waiting > (ushort)(_published - _taken))
                return Break();
            Interlocked.MemoryBarrier();        // the index before the entry it covers
            var entry = _usedAt + RingHeaderBytes + (_taken & (Size - 1)) * UsedElementBytes;
            _memory.SyncForCpu(entry, UsedElementBytes);
            var id = _memory.Read32(entry);
            var length = _memory.Read32(entry + 4);
            if (id >= (uint)Size || !_shown[(int)id] || length > _writable[(int)id])
                return Break();

            var head = (int)id;
            var tail = head;
            while (_next[tail] != None)
                tail = _next[tail];
            _next[tail] = _free;
            _free = head;
            _freeCount += _chain[head];
            _shown[head] = false;
            _taken++;
            request = head;
            written = length;
            return true;
        }

        private bool Break()
        {
            IsBroken = true;
            return false;
        }
    }
}
