#nullable enable
using System;
using DotKernel.Abi;

namespace DotKernel.Drivers
{
    /// <summary>
    /// Memory a device reads and writes by DMA (#53, plan §4, §20): physically contiguous, zeroed, counted against the
    /// device's grant; or a host test's stand-in (#61). The CPU uses <see cref="Span"/>; the device uses
    /// <see cref="PhysicalAddress"/>. Call <see cref="SyncForDevice()"/> after the CPU writes and before the device reads,
    /// and <see cref="SyncForCpu()"/> after the device writes and before the CPU reads: no-ops where DMA is coherent, cache
    /// maintenance where not. After <see cref="Close"/>, a Span kept from it faults rather than reaching other memory.
    /// </summary>
    public abstract partial class DmaBuffer
    {
        private protected DmaBuffer()
        {
        }

        public abstract int Length { get; }

        public abstract ulong PhysicalAddress { get; }

        public abstract Span<byte> Span { get; }

        /// <summary>
        /// One load or store of a little-endian value the device shares (#61): never split, repeated or left out, as a
        /// ring's index needs. The offset must be aligned to the width and inside the buffer: otherwise the process ends.
        /// They order nothing by themselves: use <c>Interlocked.MemoryBarrier</c>.
        /// </summary>
        public abstract ushort Read16(int offset);

        public abstract uint Read32(int offset);

        public abstract void Write16(int offset, ushort value);

        public abstract void Write32(int offset, uint value);

        public abstract void Write64(int offset, ulong value);

        public Status SyncForDevice() => Sync(0, Length, true);

        public Status SyncForDevice(int offset, int length) => Sync(offset, length, true);

        public Status SyncForCpu() => Sync(0, Length, false);

        public Status SyncForCpu(int offset, int length) => Sync(offset, length, false);

        public abstract void Close();

        /// <summary>
        /// A part of this buffer, as one of its own (#82): many small ones then cost one allocation. It is closed with the whole, and
        /// closing the part does nothing.
        /// </summary>
        public DmaBuffer Slice(int offset, int length)
        {
            Span.Slice(offset, length);                         // ends the process when it does not fit
            return new Part(this, offset, length);
        }

        private protected abstract Status Sync(int offset, int length, bool toDevice);

        private sealed class Part : DmaBuffer
        {
            private readonly DmaBuffer _whole;
            private readonly int _start;

            public Part(DmaBuffer whole, int start, int length)
            {
                _whole = whole;
                _start = start;
                Length = length;
            }

            public override int Length { get; }

            public override ulong PhysicalAddress => _whole.PhysicalAddress + (ulong)_start;

            public override Span<byte> Span => _whole.Span.Slice(_start, Length);

            public override ushort Read16(int offset) => _whole.Read16(At(offset, 2));

            public override uint Read32(int offset) => _whole.Read32(At(offset, 4));

            public override void Write16(int offset, ushort value) => _whole.Write16(At(offset, 2), value);

            public override void Write32(int offset, uint value) => _whole.Write32(At(offset, 4), value);

            public override void Write64(int offset, ulong value) => _whole.Write64(At(offset, 8), value);

            public override void Close()
            {
            }

            private protected override Status Sync(int offset, int length, bool toDevice) =>
                offset < 0 || length < 0 || offset > Length - length ? Status.InvalidArgument : _whole.Sync(_start + offset, length, toDevice);

            // The whole would not notice an access outside this part.
            private int At(int offset, int width)
            {
                Span.Slice(offset, width);
                return _start + offset;
            }
        }
    }
}
