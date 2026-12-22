using System;
using DotKernel.Abi;
using DotKernel.Hardware;

namespace DotKernel.Drivers
{
    /// <summary>The real buffer, over the trusted <see cref="DmaMemory"/>. Not compiled into host tests.</summary>
    public abstract partial class DmaBuffer
    {
        public static Status Allocate(DeviceGrant grant, int length, out DmaBuffer buffer, bool below4GiB = false)
        {
            var memory = DmaMemory.Allocate(grant.Handle, length, below4GiB, out var status);
            buffer = memory == null ? null : new Granted(memory);
            return status;
        }

        private sealed class Granted : DmaBuffer
        {
            private readonly DmaMemory _memory;

            public Granted(DmaMemory memory) => _memory = memory;

            public override int Length => _memory.Length;

            public override ulong PhysicalAddress => _memory.PhysicalAddress;

            public override Span<byte> Span => _memory.Span;

            public override ushort Read16(int offset) => _memory.Read16(offset);

            public override uint Read32(int offset) => _memory.Read32(offset);

            public override void Write16(int offset, ushort value) => _memory.Write16(offset, value);

            public override void Write32(int offset, uint value) => _memory.Write32(offset, value);

            public override void Write64(int offset, ulong value) => _memory.Write64(offset, value);

            public override void Close() => _memory.Close();

            private protected override Status Sync(int offset, int length, bool toDevice) => _memory.Sync(offset, length, toDevice);
        }
    }
}
