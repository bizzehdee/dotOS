using System;
using DotKernel.Abi;
using DotKernel.Hardware;

namespace DotKernel.Drivers
{
    /// <summary>
    /// Memory a device reads and writes by DMA (#53, plan §4, §20): physically contiguous, zeroed, counted against the
    /// device's <see cref="DeviceGrant"/>. The CPU uses <see cref="Span"/>; the device uses <see cref="PhysicalAddress"/>.
    /// Call <see cref="SyncForDevice()"/> after the CPU writes and before the device reads, and <see cref="SyncForCpu()"/>
    /// after the device writes and before the CPU reads: no-ops where DMA is coherent, cache maintenance where not. After
    /// <see cref="Close"/>, a Span kept from it faults rather than reaching other memory.
    /// </summary>
    public sealed class DmaBuffer
    {
        private readonly DmaMemory _memory;

        private DmaBuffer(DmaMemory memory) => _memory = memory;

        public static Status Allocate(DeviceGrant grant, int length, out DmaBuffer buffer, bool below4GiB = false)
        {
            var memory = DmaMemory.Allocate(grant.Handle, length, below4GiB, out var status);
            buffer = memory == null ? null : new DmaBuffer(memory);
            return status;
        }

        public int Length => _memory.Length;

        public ulong PhysicalAddress => _memory.PhysicalAddress;

        public Span<byte> Span => _memory.Span;

        public Status SyncForDevice() => _memory.Sync(0, Length, toDevice: true);

        public Status SyncForDevice(int offset, int length) => _memory.Sync(offset, length, toDevice: true);

        public Status SyncForCpu() => _memory.Sync(0, Length, toDevice: false);

        public Status SyncForCpu(int offset, int length) => _memory.Sync(offset, length, toDevice: false);

        public void Close() => _memory.Close();
    }
}
