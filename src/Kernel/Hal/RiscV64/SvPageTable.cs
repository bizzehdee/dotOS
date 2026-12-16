namespace DotKernel.Hal.RiscV64
{
    // Reads RISC-V Sv39, Sv48 and Sv57 page tables (privileged spec, "Supervisor-Level ISA", virtual
    // memory sections) through the higher-half direct map, to tell a page fault on an unmapped address
    // from one on a mapped page the access was not allowed. RISC-V reports both with the same scause,
    // unlike x64's error code or arm64's fault status. Read-only; M2 builds the kernel's own tables.
    // Pure: compiled into the kernel and into tests/Host.
    internal static unsafe class SvPageTable
    {
        public const ulong ModeSv39 = 8;
        public const ulong ModeSv48 = 9;
        public const ulong ModeSv57 = 10;

        public const ulong PteValid = 1UL << 0;
        public const ulong PteRead = 1UL << 1;
        public const ulong PteWrite = 1UL << 2;
        public const ulong PteExecute = 1UL << 3;

        private const int ModeShift = 60;
        private const ulong PpnMask = (1UL << 44) - 1;
        private const int PtePpnShift = 10;
        private const int PageShift = 12;
        private const int IndexBits = 9;
        private const ulong IndexMask = (1UL << IndexBits) - 1;
        private const int PteSize = 8;

        // Finds the leaf entry that maps virtualAddress under satp, reading each table at
        // hhdmOffset + its physical address. False when the address is not mapped: a non-canonical
        // address, an invalid or reserved entry on the way, a misaligned superpage, or a mode other
        // than Sv39, Sv48 or Sv57.
        public static bool TryFindLeaf(ulong satp, ulong virtualAddress, ulong hhdmOffset, out ulong pte)
        {
            pte = 0;
            var levels = (satp >> ModeShift) switch
            {
                ModeSv39 => 3,
                ModeSv48 => 4,
                ModeSv57 => 5,
                _ => 0,
            };
            if (levels == 0)
                return false;

            // Bits above the highest translated bit must all equal it.
            var addressBits = PageShift + IndexBits * levels;
            var upper = virtualAddress >> (addressBits - 1);
            var allOnes = ~0UL >> (addressBits - 1);
            if (upper != 0 && upper != allOnes)
                return false;

            var table = (satp & PpnMask) << PageShift;
            for (var level = levels - 1; level >= 0; level--)
            {
                var index = (virtualAddress >> (PageShift + IndexBits * level)) & IndexMask;
                var entry = *(ulong*)(hhdmOffset + table + index * PteSize);
                if ((entry & PteValid) == 0)
                    return false;
                if ((entry & PteWrite) != 0 && (entry & PteRead) == 0)
                    return false;

                var ppn = (entry >> PtePpnShift) & PpnMask;
                if ((entry & (PteRead | PteExecute)) != 0)
                {
                    // A superpage's physical page number must be aligned to its size.
                    var lowBits = (1UL << (IndexBits * level)) - 1;
                    if ((ppn & lowBits) != 0)
                        return false;
                    pte = entry;
                    return true;
                }

                table = ppn << PageShift;
            }

            return false;
        }
    }
}
