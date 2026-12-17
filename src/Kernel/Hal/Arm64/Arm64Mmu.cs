using DotKernel.Hal.Contracts;
using DotKernel.Hal.Paging;

namespace DotKernel.Hal.Arm64
{
    // The kernel's half (TTBR1). TTBR0 keeps the entry stub's UART mapping until user address spaces
    // take it over (M6).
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

        // MAIR_EL1, attribute n in byte n (Arm ARM D24.2.94): 0 Normal write-back read/write-allocate,
        // 1 Normal non-cacheable, 2 Device-nGnRnE (the entry stub's PL011 mapping uses it), the rest 0.
        private const ulong MairLayout = 0x0000_0000_0000_44FF;

        private static PageTableMemory s_memory;
        private static ulong s_ttbr0;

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
            Instructions.WriteTtbr0(s_ttbr0);
        }

        // TLBI ... IS reaches every CPU in the inner shareable domain.
        public static bool InvalidatesEverywhere => true;

        public static void InvalidateEverywhere(VirtAddr virtualAddress) => Instructions.InvalidatePageEverywhere(virtualAddress.Value);
    }
}
