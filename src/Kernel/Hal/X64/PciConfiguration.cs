namespace DotKernel.Hal.X64
{
    /// <summary>
    /// The configuration space of PCI functions through the ports 0xCF8 and 0xCFC, which the kernel keeps for itself (HardwareRules): only what
    /// the IOMMUs need, with the caller holding the lock around them, or before any process runs.
    /// </summary>
    internal static class PciConfiguration
    {
        public const uint MsiCapability = 5;

        private const ushort AddressPort = 0xCF8;
        private const ushort DataPort = 0xCFC;
        private const uint Command = 0x04;              // the status is above it
        private const uint HasCapabilities = 1U << 20;
        private const uint BusMaster = 1U << 2;
        private const uint FirstCapability = 0x34;
        private const int MaxCapabilities = 48;

        /// <summary>All ones when there is no such function.</summary>
        public static uint Read(uint requesterId, uint offset)
        {
            Instructions.OutDword(AddressPort, AddressOf(requesterId, offset));
            return Instructions.InDword(DataPort);
        }

        public static bool TryFindCapability(uint requesterId, uint id, out uint at)
        {
            at = 0;
            var command = Read(requesterId, Command);
            if (command == uint.MaxValue || (command & HasCapabilities) == 0)
                return false;
            at = Read(requesterId, FirstCapability) & 0xFC;
            for (var i = 0; i < MaxCapabilities && at >= 0x40; i++)
            {
                var header = Read(requesterId, at);
                if ((header & 0xFF) == id)
                    return true;
                at = header >> 8 & 0xFC;
            }

            return false;
        }

        /// <summary>One message to <paramref name="address"/>, and the function may write to memory, which a message is.</summary>
        public static void EnableMsi(uint requesterId, uint capability, ulong address, uint data)
        {
            const uint enable = 1U << 16;
            const uint messages = 7U << 20;
            const uint isWide = 1U << 23;
            var control = Read(requesterId, capability) & ~(enable | messages);
            Write(requesterId, capability, control);
            Write(requesterId, capability + 4, (uint)address);
            if ((control & isWide) != 0)
                Write(requesterId, capability + 8, (uint)(address >> 32));
            Write(requesterId, capability + ((control & isWide) != 0 ? 12U : 8), data);
            Write(requesterId, capability, control | enable);
            Write(requesterId, Command, (Read(requesterId, Command) & 0xFFFF) | BusMaster);     // zeros leave the status as it is
        }

        private static void Write(uint requesterId, uint offset, uint value)
        {
            Instructions.OutDword(AddressPort, AddressOf(requesterId, offset));
            Instructions.OutDword(DataPort, value);
        }

        private static uint AddressOf(uint requesterId, uint offset) => 1U << 31 | (requesterId & 0xFFFF) << 8 | (offset & 0xFC);
    }
}
