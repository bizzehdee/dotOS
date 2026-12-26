namespace DotKernel.Hal.RiscV64
{
    /// <summary>
    /// What the RISC-V IOMMU reads and writes in memory (#73; specification 20260222, chapters 3 and 4): directory entries, commands and fault
    /// records, as 64-bit words. Pure: tested on the host.
    /// </summary>
    internal static class RiscVIommuFormat
    {
        public const ulong Valid = 1;

        private const int PpnShift = 10;            // in directory entries and queue bases
        private const ulong ModeSv39 = 8UL << 60;
        private const ulong ModeSv48 = 9UL << 60;

        private const ulong OpcodeInvalidate = 1;
        private const ulong OpcodeFence = 2;
        private const ulong OpcodeDirectory = 3;

        public static ulong Pointer(ulong physical) => (physical >> 12) << PpnShift;

        public static ulong Address(ulong entry) => ((entry >> PpnShift) & ((1UL << 44) - 1)) << 12;

        /// <summary>The number of a context in its table, and of the entries above it: the lowest first.</summary>
        public static uint Index(uint deviceId, int level, bool isExtended)
        {
            var lowest = isExtended ? 6 : 7;
            return level == 0 ? deviceId & ((1u << lowest) - 1) : (deviceId >> (lowest + 9 * (level - 1))) & 511;
        }

        /// <summary>The widest device id that a directory of so many levels has.</summary>
        public static uint LastDevice(int levels, bool isExtended) => levels == 3 ? 0xFF_FFFF : (1u << ((isExtended ? 6 : 7) + 9 * (levels - 1))) - 1;

        /// <summary>A context's third word: the address space's number, by which its cached entries are dropped.</summary>
        public static ulong Attributes(uint domain) => (ulong)domain << 12;

        /// <summary>A context's fourth word: the CPU's own page-table format.</summary>
        public static ulong FirstStage(ulong root, bool isSv48) => (isSv48 ? ModeSv48 : ModeSv39) | (root >> 12);

        public static ulong InvalidateSpace(uint domain) => OpcodeInvalidate | ((ulong)domain << 12) | (1UL << 32);

        public static ulong InvalidateDevice(uint deviceId) => OpcodeDirectory | (1UL << 33) | ((ulong)deviceId << 40);

        public static ulong InvalidateAllDevices => OpcodeDirectory;

        public static ulong InvalidateAllSpaces => OpcodeInvalidate;

        /// <summary>Done when all before it is, and when what devices read and wrote before is where everybody sees it.</summary>
        public static ulong Fence => OpcodeFence | (1UL << 12) | (1UL << 13);

        /// <summary>The first word of a fault record; false for one that no device's access caused.</summary>
        public static bool TryReadFault(ulong word, out uint deviceId, out uint cause, out bool isWrite)
        {
            const uint write = 3;
            const uint translatedWrite = 7;
            var type = (uint)(word >> 34) & 63;
            deviceId = (uint)(word >> 40);
            cause = (uint)word & 0xFFF;
            // A cause of the CPU's own kind says it by itself; QEMU 10.2.1 gives a refused read the type of a write.
            isWrite = cause < 256 ? cause is 6 or 7 or 15 or 23 : type is write or translatedWrite;
            return type != 0;
        }
    }
}
