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

        private protected abstract Status Sync(int offset, int length, bool toDevice);
    }
}
