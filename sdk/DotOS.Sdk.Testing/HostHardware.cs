using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Threading;
using DotOS.Abi;
using DotOS.Drivers;

namespace DotOS.Sdk.Testing
{
    /// <summary>
    /// The machine's memory as a simulated device sees it (#61): what a driver gives a device is a bus address, and the
    /// device reads and writes there. Only <see cref="Allocate"/>d buffers exist; an access outside one throws, as an IOMMU
    /// would refuse it.
    /// </summary>
    /// <param name="first">Where its first buffer is: above 4 GiB, so a driver that drops an address's top half is found out, unless the device reaches less.</param>
    public sealed class HostMemory(ulong first = 0x1_0000_0000)
    {
        private const int PageBytes = 4096;

        private readonly object _lock = new();
        private readonly List<HostDmaBuffer> _buffers = new();
        private ulong _next = first;

        /// <summary>A zeroed, page-aligned DMA buffer; buffers never touch, so running past one is an error.</summary>
        public DmaBuffer Allocate(int length)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
            lock (_lock)
            {
                var buffer = new HostDmaBuffer(this, _next, length);
                _next += (ulong)((length + PageBytes - 1) / PageBytes + 1) * PageBytes;
                _buffers.Add(buffer);
                return buffer;
            }
        }

        /// <summary>The bytes at a bus address, for the device's side.</summary>
        public Span<byte> At(ulong address, int length)
        {
            lock (_lock)
            {
                foreach (var buffer in _buffers)
                {
                    if (address >= buffer.PhysicalAddress && address - buffer.PhysicalAddress <= (ulong)buffer.Length
                        && (ulong)length <= (ulong)buffer.Length - (address - buffer.PhysicalAddress))
                        return buffer.Span.Slice((int)(address - buffer.PhysicalAddress), length);
                }
            }

            throw new InvalidOperationException($"the device used 0x{address:x}+{length}, which is no DMA buffer");
        }

        internal void Free(HostDmaBuffer buffer)
        {
            lock (_lock)
                _buffers.Remove(buffer);
        }
    }

    /// <summary>A <see cref="DmaBuffer"/> in a <see cref="HostMemory"/>.</summary>
    internal sealed class HostDmaBuffer(HostMemory memory, ulong address, int length) : DmaBuffer
    {
        private readonly byte[] _bytes = new byte[length];
        private volatile bool _closed;

        public override int Length => _bytes.Length;

        public override ulong PhysicalAddress => address;

        public override Span<byte> Span => _closed ? throw new ObjectDisposedException(nameof(DmaBuffer)) : _bytes;

        public override ushort Read16(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(Aligned(offset, 2));

        public override uint Read32(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(Aligned(offset, 4));

        public override void Write16(int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(Aligned(offset, 2), value);

        public override void Write32(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Aligned(offset, 4), value);

        public override void Write64(int offset, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(Aligned(offset, 8), value);

        public override void Close()
        {
            _closed = true;
            memory.Free(this);
        }

        private protected override Status Sync(int offset, int length, bool toDevice) =>
            _closed ? Status.InvalidHandle : offset < 0 || length < 0 || offset > Length - length ? Status.InvalidArgument : Status.Ok;

        private Span<byte> Aligned(int offset, int width) =>
            offset % width == 0 ? Span.Slice(offset, width) : throw new ArgumentException($"offset {offset} is not aligned to {width}");
    }

    /// <summary>An interrupt a test, or a simulated device, raises.</summary>
    public sealed class HostIrq : Irq
    {
        private readonly object _lock = new();
        private bool _raised;
        private bool _removed;
        private bool _closed;

        public HostIrq(bool isMsi = true, ulong address = 0xFEE0_0000, uint data = 0x40) : base(isMsi, isMsi ? address : 0, isMsi ? data : 0)
        {
        }

        /// <summary>How often the driver acknowledged it.</summary>
        public int Acknowledged { get; private set; }

        /// <summary>The device interrupts: wakes the waiting thread, or the next to wait. Several raises before a wait are one.</summary>
        public void Raise() => Set(ref _raised);

        /// <summary>The device is being removed: every wait gives <see cref="Status.DeviceRemoved"/>.</summary>
        public void Remove() => Set(ref _removed);

        public override Status Wait() => Take(Timeout.InfiniteTimeSpan);

        public override Status Wait(ulong milliseconds) => Take(TimeSpan.FromMilliseconds(Math.Clamp(milliseconds, 1, int.MaxValue)));

        public override Status Acknowledge()
        {
            lock (_lock)
                Acknowledged++;
            return Status.Ok;
        }

        public override void Close() => Set(ref _closed);

        internal override void MarkRemoved() => Remove();

        private void Set(ref bool flag)
        {
            lock (_lock)
            {
                flag = true;
                Monitor.PulseAll(_lock);
            }
        }

        private Status Take(TimeSpan timeout)
        {
            var end = timeout == Timeout.InfiniteTimeSpan ? long.MaxValue : Environment.TickCount64 + (long)timeout.TotalMilliseconds;
            lock (_lock)
            {
                while (true)
                {
                    if (_removed)
                        return Status.DeviceRemoved;
                    if (_closed)
                        return Status.InvalidHandle;
                    if (_raised)
                    {
                        _raised = false;
                        return Status.Ok;
                    }

                    var left = end == long.MaxValue ? Timeout.Infinite : (int)Math.Max(0, end - Environment.TickCount64);
                    if (left == 0)
                        return Status.TimedOut;
                    Monitor.Wait(_lock, left);
                }
            }
        }
    }

    /// <summary>
    /// A device's registers in memory (#61). Plain storage as it is; a simulated device overrides <see cref="Reading"/> and
    /// <see cref="Written"/> to act on them. Accesses are checked as the real blocks check them, and throw.
    /// </summary>
    public class HostRegisterBlock(int length) : RegisterBlock
    {
        private readonly byte[] _bytes = new byte[length];

        public override ulong Length => (ulong)_bytes.Length;

        public override bool IsGone => Gone;

        /// <summary>Set by a test to take the device away: reads then give all ones, and writes do nothing.</summary>
        public bool Gone { get; set; }

        /// <summary>The registers as they stand, for the device's side.</summary>
        public Span<byte> Bytes => _bytes;

        public override byte Read8(ulong offset) => (byte)Read(offset, 1);

        public override ushort Read16(ulong offset) => (ushort)Read(offset, 2);

        public override uint Read32(ulong offset) => (uint)Read(offset, 4);

        public override ulong Read64(ulong offset) => Read(offset, 8);

        public override void Write8(ulong offset, byte value) => Write(offset, 1, value);

        public override void Write16(ulong offset, ushort value) => Write(offset, 2, value);

        public override void Write32(ulong offset, uint value) => Write(offset, 4, value);

        public override void Write64(ulong offset, ulong value) => Write(offset, 8, value);

        /// <summary>For what the device does of its own accord, such as to announce an event: none of the driver's accesses falls into it.</summary>
        public void Act(Action change)
        {
            lock (_bytes)
                change();
        }

        /// <summary>Before the driver reads: put in <see cref="Bytes"/> what it is to find.</summary>
        protected virtual void Reading(int offset, int width)
        {
        }

        /// <summary>After the driver wrote: <see cref="Bytes"/> holds the new value.</summary>
        protected virtual void Written(int offset, int width)
        {
        }

        private ulong Read(ulong offset, int width)
        {
            var at = Check(offset, width);
            if (Gone)
                return ulong.MaxValue;
            // One access at a time, as a device sees them: a driver's threads may use it at once.
            lock (_bytes)
            {
                Reading(at, width);
                ulong value = 0;
                for (var i = width - 1; i >= 0; i--)
                    value = value << 8 | _bytes[at + i];
                return value;
            }
        }

        private void Write(ulong offset, int width, ulong value)
        {
            var at = Check(offset, width);
            if (Gone)
                return;
            lock (_bytes)
            {
                for (var i = 0; i < width; i++)
                    _bytes[at + i] = (byte)(value >> (8 * i));
                Written(at, width);
            }
        }

        private int Check(ulong offset, int width)
        {
            if (offset % (ulong)width != 0 || offset > Length || (ulong)width > Length - offset)
                throw new ArgumentOutOfRangeException(nameof(offset), $"a {width}-byte access at 0x{offset:x} of a block of {Length}");
            return (int)offset;
        }
    }
}
