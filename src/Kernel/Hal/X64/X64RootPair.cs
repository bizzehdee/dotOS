namespace DotKernel.Hal.X64
{
    /// <summary>
    /// The two CR3 values of an address space while programs run on page tables without the kernel (#113). The program's root is the
    /// frame after the kernel's. With PCIDs each has its own: the program's is the kernel's with bit 11 set, so half as many address
    /// spaces can have one. Pure: compiled into the kernel and into tests/Host.
    /// </summary>
    internal static class X64RootPair
    {
        public const ulong ProgramRootOffset = 4096;

        /// <summary>How many PCIDs there are for address spaces, 0 included.</summary>
        public const int PcidCount = 2048;

        // CR3 bit 63 with CR4.PCIDE: keep the TLB entries of the PCID that is loaded (Intel SDM vol. 3A, "MOV to CR3").
        private const ulong KeepEntries = 1UL << 63;

        /// <summary>The kernel's: with every page it has. Its entries are kept each time it is loaded.</summary>
        public static ulong Kernel(ulong root, int pcid, bool hasPcids) => hasPcids ? root | (uint)pcid | KeepEntries : root;

        /// <summary>The program's. PCID 0 is what address spaces without one share, so its entries never outlive a stay in the kernel.</summary>
        public static ulong Program(ulong root, int pcid, bool hasPcids) =>
            !hasPcids ? root + ProgramRootOffset
            : (root + ProgramRootOffset) | (uint)ProgramPcid(pcid) | (pcid == 0 ? 0 : KeepEntries);

        public static int ProgramPcid(int pcid) => pcid | PcidCount;

        /// <summary>That value, but dropping what the TLB has for its PCID.</summary>
        public static ulong Flushing(ulong value) => value & ~KeepEntries;
    }
}
