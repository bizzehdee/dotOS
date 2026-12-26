namespace DotKernel.Hal.Arm64
{
    /// <summary>
    /// What an SMMUv3 reads and writes in memory (#73; Arm IHI 0070 D.a, chapters 4, 5 and 7): stream table entries and context descriptors of
    /// eight 64-bit words, commands of two and event records of four. Only stage 1 translates, for the non-secure EL1. Pure: tested on the host.
    /// </summary>
    internal static class SmmuFormat
    {
        public const ulong Valid = 1;

        private const ulong Stage1Translates = 5UL << 1;

        /// <summary>A first-level entry, for 2^(span - 1) stream table entries.</summary>
        public static ulong StreamTable(ulong physical, int span) => physical | (uint)span;

        public static ulong StreamTableAddress(ulong entry) => entry & 0x000F_FFFF_FFFF_FFC0;

        /// <summary>A stream table entry's first word.</summary>
        public static ulong Stream(ulong contextDescriptor) => contextDescriptor | Stage1Translates | Valid;

        /// <summary>
        /// Its second word: how context descriptors are read (S1CIR, S1COR, S1CSH) and that a request's shareability stays (SHCFG, only where
        /// it can be changed at all).
        /// </summary>
        public static ulong StreamAttributes(bool isCoherent, bool canOverride) =>
            (isCoherent ? (1UL << 2) | (1UL << 4) | (3UL << 6) : 0) | (canOverride ? 1UL << 44 : 0);

        /// <summary>
        /// A context descriptor's first word: 4 KiB pages and 48 bits through the first table base, none through the second, faults recorded and
        /// given to the device as errors (R, A), and an address space number that is not the CPUs' (ASET).
        /// </summary>
        /// <param name="outputSize">As in SMMU_IDR5.OAS.</param>
        public static ulong Context(uint domain, uint outputSize, bool isCoherent)
        {
            const ulong size48 = 64 - 48;
            const ulong noSecondBase = 1UL << 30;
            const ulong valid = 1UL << 31;
            const ulong is64Bit = 1UL << 41;
            const ulong recordAndAbort = 3UL << 45;
            const ulong ownNumbers = 1UL << 47;
            var walks = isCoherent ? (1UL << 8) | (1UL << 10) | (3UL << 12) : 0;
            return size48 | walks | noSecondBase | valid | ((ulong)outputSize << 32) | is64Bit | recordAndAbort | ownNumbers | ((ulong)domain << 48);
        }

        /// <summary>The stream's entry, all entries above it, and its context descriptor.</summary>
        public static ulong InvalidateStream(uint stream) => 0x03 | ((ulong)stream << 32);

        public static ulong InvalidateAllStreams => 0x04;

        /// <summary>The second word of <see cref="InvalidateAllStreams"/>.</summary>
        public static ulong AllStreams => 31;

        public static ulong InvalidateSpace(uint domain) => 0x11 | ((ulong)domain << 48);

        public static ulong InvalidateAllSpaces => 0x30;

        /// <summary>Consumed when all before it is done, and what devices read and wrote through it is over.</summary>
        public static ulong Sync => 0x46;

        /// <summary>The first two words of an event record; false for one that is not about a device's access.</summary>
        public static bool TryReadEvent(ulong first, ulong second, out uint stream, out uint type, out bool isWrite, out bool hasAddress)
        {
            type = (uint)first & 0xFF;
            stream = (uint)(first >> 32);
            hasAddress = type is >= 0x10 and <= 0x13;       // translation, address size, access flag, permission
            isWrite = hasAddress && (second >> 35 & 1) == 0;
            return type is >= 0x01 and <= 0x13;
        }

        /// <summary>The address bits of a size as the ID registers give it.</summary>
        public static int AddressBits(uint outputSize) => outputSize switch
        {
            0 => 32,
            1 => 36,
            2 => 40,
            3 => 42,
            4 => 44,
            _ => 48,
        };
    }
}
