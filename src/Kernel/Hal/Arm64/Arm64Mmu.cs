using DotKernel.Hal.Contracts;
using DotKernel.Hal.Paging;

namespace DotKernel.Hal.Arm64
{
    // The kernel's half (TTBR1) and user roots in TTBR0 (#29), tagged with ASIDs. TTBR0 keeps the entry
    // stub's UART mapping until the console moves into the kernel's tables (LeaveBootTtbr0).
    internal sealed unsafe class Arm64Mmu : IHalMmu
    {
        // TCR_EL1 (Arm ARM D24.2.193): T1SZ bits 21:16, TG1 bits 31:30 (0b10 = 4 KiB).
        private const int T1SzShift = 16;
        private const ulong T1SzMask = 0x3F;
        private const int Tg1Shift = 30;
        private const ulong Tg1Mask = 0x3;
        private const ulong Tg1FourKiB = 0b10;
        private const ulong T1SzFourLevels = 16;
        private const ulong TtbrAddressMask = 0x0000_FFFF_FFFF_F000;

        // TCR_EL1.A1 (bit 22) picks the ASID from TTBR1 when set; AS (bit 36) makes ASIDs 16 bits wide.
        private const ulong TcrAsidFromTtbr1 = 1UL << 22;
        private const ulong TcrAsid16 = 1UL << 36;
        private const int TtbrAsidShift = 48;

        // ID_AA64MMFR0_EL1.ASIDBits, bits 7:4: 0b0000 is 8 bits, 0b0010 16 (Arm ARM D24.2.64).
        private const int AsidBitsShift = 4;
        private const ulong AsidBitsMask = 0xF;
        private const ulong AsidBits16 = 0b0010;

        // MAIR_EL1, attribute n in byte n (Arm ARM D24.2.94): 0 Normal write-back read/write-allocate,
        // 1 Normal non-cacheable, 2 Device-nGnRnE (the entry stub's PL011 mapping uses it), the rest 0.
        private const ulong MairLayout = 0x0000_0000_0000_44FF;

        private static PageTableMemory s_memory;
        private static ulong s_ttbr0;
        private static ulong s_tcr;
        private static int s_asidCount;

        // TTBR0 when no user address space is active: a table with no entries.
        private static ulong s_emptyRoot;

        private Arm64Mmu()
        {
        }

        public static string FormatName => "VMSAv8-64 4 KiB 4-level";

        public static PhysAddr CurrentRoot => new(Instructions.ReadTtbr1() & TtbrAddressMask);

        // The format assumes what Limine sets by default: a 4 KiB granule and 48-bit kernel addresses.
        // Programs MAIR, which takes effect for mappings in use only after the TLB flush in Activate;
        // attribute 1, which changes from Limine's framebuffer type, is in no mapping the kernel keeps.
        public static bool Initialise(PageTableMemory memory)
        {
            s_memory = memory;
            var tcr = Instructions.ReadTcr();
            if (((tcr >> T1SzShift) & T1SzMask) != T1SzFourLevels || ((tcr >> Tg1Shift) & Tg1Mask) != Tg1FourKiB)
                return false;
            Instructions.WriteMair(MairLayout);
            s_ttbr0 = Instructions.ReadTtbr0();

            // ASIDs come from TTBR0, 16 bits wide where the CPU has them. Takes effect with Activate's TLB flush.
            var wide = ((Instructions.ReadIdAa64Mmfr0() >> AsidBitsShift) & AsidBitsMask) == AsidBits16;
            s_asidCount = wide ? 1 << 16 : 1 << 8;
            s_tcr = (tcr & ~TcrAsidFromTtbr1 & ~TcrAsid16) | (wide ? TcrAsid16 : 0);
            Instructions.WriteTcr(s_tcr);
            return Instructions.ReadMair() == MairLayout;
        }

        public static bool SupportsPageSize(PageSize size) => true;

        public static bool TryCreateRoot(out PhysAddr root) => PageTableEditor<Arm64PageTableFormat>.TryCreateRoot(s_memory, out root);

        public static MapResult Map(PhysAddr root, VirtAddr virtualAddress, PhysAddr physical, PageFlags flags, PageSize size) =>
            PageTableEditor<Arm64PageTableFormat>.Map(s_memory, root, virtualAddress, physical, flags, size);

        public static UnmapResult Unmap(PhysAddr root, VirtAddr virtualAddress, PageSize size) =>
            PageTableEditor<Arm64PageTableFormat>.Unmap(s_memory, root, virtualAddress, size);

        public static bool Translate(PhysAddr root, VirtAddr virtualAddress, out PhysAddr physical, out PageFlags flags, out PageSize size) =>
            PageTableEditor<Arm64PageTableFormat>.Translate(s_memory, root, virtualAddress, out physical, out flags, out size);

        public static void Activate(PhysAddr root) => Instructions.SwitchPageTables(root.Value);

        public static void InvalidateLocal(VirtAddr virtualAddress) => Instructions.InvalidatePage(virtualAddress.Value);

        // MAIR and TTBR0 (the UART mapping from Entry.S) are per-CPU registers (#24); TCR is Limine's on
        // every CPU.
        public static void InitialiseCpu()
        {
            Instructions.WriteMair(MairLayout);
            Instructions.WriteTcr(s_tcr);
            Instructions.WriteTtbr0(s_ttbr0);
        }

        /// <summary>Once the console no longer needs the entry stub's TTBR0 mapping (#29): TTBR0 empty, here and on every CPU started later.</summary>
        internal static void LeaveBootTtbr0()
        {
            s_ttbr0 = s_emptyRoot;
            Instructions.WriteTtbr0(s_emptyRoot);
            Instructions.TlbInvalidateAll();
        }

        // TTBR0 covers [0, 2^48) with T0SZ = 16; the whole root is the user's.
        public static ulong UserLimit => 1UL << 48;

        public static int UserRootEntries => 512;

        // User roots are tables of their own; the kernel's root is never shared. The empty root TTBR0 holds when no
        // user address space is active is made here.
        public static bool PrepareKernelRoot(PhysAddr kernelRoot)
        {
            if (!PageTableEditor<Arm64PageTableFormat>.TryCreateRoot(s_memory, out var empty))
                return false;
            s_emptyRoot = empty.Value;
            return true;
        }

        public static bool TryCreateUserRoot(PhysAddr kernelRoot, out PhysAddr root) =>
            PageTableEditor<Arm64PageTableFormat>.TryCreateRoot(s_memory, out root);

        public static int UserRootFrames => 1;

        public static bool TryGetProgramRoot(PhysAddr root, out PhysAddr program)
        {
            program = root;
            return false;
        }

        public static void DestroyUserHalf(PhysAddr root, delegate*<ulong, ulong, void> freeLeaf) =>
            PageTableEditor<Arm64PageTableFormat>.DestroyUserHalf(s_memory, root, UserRootEntries, freeLeaf);

        public static int AsidCount => s_asidCount;

        public static void ActivateUser(PhysAddr root, int asid, bool flush)
        {
            Instructions.WriteTtbr0(root.Value | ((ulong)asid << TtbrAsidShift));
            if (flush)
                Instructions.InvalidateAsid((ulong)asid << TtbrAsidShift);
        }

        public static void ActivateKernelOnly() => Instructions.WriteTtbr0(s_emptyRoot);

        public static void InvalidateAsidLocal(int asid) => Instructions.InvalidateAsid((ulong)asid << TtbrAsidShift);

        public static void InvalidateAsidEverywhere(int asid) => Instructions.InvalidateAsidEverywhere((ulong)asid << TtbrAsidShift);

        // Arm ARM B2.2.5 (#116): clean each data cache line to the point of unification, then drop the instruction caches. The
        // whole cache, not the address: the code is written through the direct map and fetched through a user address, and a
        // VIPT instruction cache may keep a line per alias. CTR_EL0.IDC and DIC, which would allow less, may differ per CPU.
        public static void CleanInstructions(ulong address, ulong bytes)
        {
            var line = Arm64Cpu.DataCacheLine;
            var end = address + bytes;
            for (var at = address & ~(line - 1); at < end; at += line)
                Instructions.CleanDataCacheLineToUnification(at);
        }

        public static void SynchroniseInstructions() => Instructions.SynchroniseInstructionCaches();

        public static bool SynchronisesInstructionsEverywhere => true;

        // TLBI ... IS reaches every CPU in the inner shareable domain.
        public static bool InvalidatesEverywhere => true;

        public static void InvalidateEverywhere(VirtAddr virtualAddress) => Instructions.InvalidatePageEverywhere(virtualAddress.Value);
    }
}
