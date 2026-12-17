using DotKernel.Hal.Contracts;
using DotKernel.Hal.Paging;

namespace DotKernel.Hal.RiscV64
{
    // Sv48, or Sv39 on a hart without it: whichever Limine enabled, read from satp at Initialise.
    // Cache modes need Svpbmt, which the device tree reports (RiscV64Cpu.Detect runs first).
    internal sealed unsafe class RiscV64Mmu : IHalMmu
    {
        private const int ModeShift = 60;
        private const ulong PpnMask = (1UL << 44) - 1;

        private static PageTableMemory s_memory;
        private static ulong s_mode;

        private RiscV64Mmu()
        {
        }

        public static string FormatName => s_mode == SvPageTable.ModeSv48 ? "Sv48" : "Sv39";

        public static PhysAddr CurrentRoot => new((Instructions.SatpRead() & PpnMask) << 12);

        public static bool Initialise(PageTableMemory memory)
        {
            s_memory = memory;
            s_mode = Instructions.SatpRead() >> ModeShift;
            SvEntry.PageBasedMemoryTypes = RiscV64Cpu.Has(RiscVExtension.Svpbmt);
            return s_mode == SvPageTable.ModeSv48 || s_mode == SvPageTable.ModeSv39;
        }

        public static bool SupportsPageSize(PageSize size) => true;

        public static bool TryCreateRoot(out PhysAddr root) => PageTableEditor<Sv48PageTableFormat>.TryCreateRoot(s_memory, out root);

        public static MapResult Map(PhysAddr root, VirtAddr virtualAddress, PhysAddr physical, PageFlags flags, PageSize size) =>
            s_mode == SvPageTable.ModeSv48
                ? PageTableEditor<Sv48PageTableFormat>.Map(s_memory, root, virtualAddress, physical, flags, size)
                : PageTableEditor<Sv39PageTableFormat>.Map(s_memory, root, virtualAddress, physical, flags, size);

        public static UnmapResult Unmap(PhysAddr root, VirtAddr virtualAddress, PageSize size) =>
            s_mode == SvPageTable.ModeSv48
                ? PageTableEditor<Sv48PageTableFormat>.Unmap(s_memory, root, virtualAddress, size)
                : PageTableEditor<Sv39PageTableFormat>.Unmap(s_memory, root, virtualAddress, size);

        public static bool Translate(PhysAddr root, VirtAddr virtualAddress, out PhysAddr physical, out PageFlags flags, out PageSize size) =>
            s_mode == SvPageTable.ModeSv48
                ? PageTableEditor<Sv48PageTableFormat>.Translate(s_memory, root, virtualAddress, out physical, out flags, out size)
                : PageTableEditor<Sv39PageTableFormat>.Translate(s_memory, root, virtualAddress, out physical, out flags, out size);

        // ASID 0, the same mode as before.
        public static void Activate(PhysAddr root) => Instructions.SwitchPageTables((s_mode << ModeShift) | (root.Value >> 12));

        public static void InvalidateLocal(VirtAddr virtualAddress) => Instructions.InvalidatePage(virtualAddress.Value);

        // satp, written by Activate, is the only per-hart MMU register the kernel sets.
        public static void InitialiseCpu()
        {
        }

        // Without Svinval's broadcast, and since SBI RFENCE does not promise to wait for the other harts,
        // the kernel sends each hart an IPI (#24).
        public static bool InvalidatesEverywhere => false;

        public static void InvalidateEverywhere(VirtAddr virtualAddress) => InvalidateLocal(virtualAddress);
    }
}
