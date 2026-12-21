namespace DotKernel.Drivers
{
    /// <summary>
    /// A device's registers (#53, plan §4, §8): memory-mapped (<see cref="MmioRegisterBlock"/>), x86 I/O ports
    /// (<see cref="PortRegisterBlock"/>), or a simulated device in a host test (§16). Offsets are from the block's start.
    /// An access outside the block, or a memory-mapped one not aligned to its width, is a driver's bug: the process ends.
    /// </summary>
    public abstract class RegisterBlock
    {
        /// <summary>Its size in bytes (ports, for a port block).</summary>
        public abstract ulong Length { get; }

        /// <summary>Whether the capability behind it is gone: revoked, closed, or the device removed (§8.2).</summary>
        public abstract bool IsGone { get; }

        public abstract byte Read8(ulong offset);

        public abstract ushort Read16(ulong offset);

        public abstract uint Read32(ulong offset);

        public abstract ulong Read64(ulong offset);

        public abstract void Write8(ulong offset, byte value);

        public abstract void Write16(ulong offset, ushort value);

        public abstract void Write32(ulong offset, uint value);

        public abstract void Write64(ulong offset, ulong value);
    }
}
