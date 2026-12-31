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
        private const int AsidShift = 44;
        private const ulong AsidMask = 0xFFFF;

        private static PageTableMemory s_memory;
        private static ulong s_mode;
        private static ulong s_kernelSatp;
        private static int s_asidCount;

        private RiscV64Mmu()
        {
        }

        public static string FormatName => s_mode == SvPageTable.ModeSv48 ? "Sv48" : "Sv39";

        public static PhysAddr CurrentRoot => new((Instructions.SatpRead() & PpnMask) << 12);

        public static bool Initialise(PageTableMemory memory)
        {
            s_memory = memory;
            var satp = Instructions.SatpRead();
            s_mode = satp >> ModeShift;
            SvEntry.PageBasedMemoryTypes = RiscV64Cpu.Has(RiscVExtension.Svpbmt);

            // ASIDLEN: the ASID bits that hold a written 1 (privileged spec, "satp"). The translation is unchanged.
            Instructions.SatpWrite(satp | (AsidMask << AsidShift));
            var asidBits = (Instructions.SatpRead() >> AsidShift) & AsidMask;
            Instructions.SatpWrite(satp);
            Instructions.FenceAll();
            s_asidCount = (int)asidBits + 1;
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

        /// <summary>What satp holds while no user address space is active.</summary>
        internal static ulong KernelSatp => s_kernelSatp;

        // satp, written by Activate, is the only per-hart MMU register the kernel sets.
        public static void InitialiseCpu()
        {
        }

        // Without Svinval's broadcast, and since SBI RFENCE does not promise to wait for the other harts,
        // the kernel sends each hart an IPI (#24).
        public static bool InvalidatesEverywhere => false;

        public static void InvalidateEverywhere(VirtAddr virtualAddress) => InvalidateLocal(virtualAddress);

        public static ulong UserLimit => s_mode == SvPageTable.ModeSv48 ? 1UL << 47 : 1UL << 38;

        public static int UserRootEntries => 256;

        public static bool PrepareKernelRoot(PhysAddr kernelRoot)
        {
            s_kernelSatp = (s_mode << ModeShift) | (kernelRoot.Value >> 12);
            return s_mode == SvPageTable.ModeSv48
                ? PageTableEditor<Sv48PageTableFormat>.FillKernelHalf(s_memory, kernelRoot)
                : PageTableEditor<Sv39PageTableFormat>.FillKernelHalf(s_memory, kernelRoot);
        }

        public static bool TryCreateUserRoot(PhysAddr kernelRoot, out PhysAddr root)
        {
            if (!PageTableEditor<Sv48PageTableFormat>.TryCreateRoot(s_memory, out root))
                return false;
            if (s_mode == SvPageTable.ModeSv48)
                PageTableEditor<Sv48PageTableFormat>.CopyKernelHalf(s_memory, kernelRoot, root);
            else
                PageTableEditor<Sv39PageTableFormat>.CopyKernelHalf(s_memory, kernelRoot, root);
            return true;
        }

        public static int UserRootFrames => 1;

        public static bool TryGetProgramRoot(PhysAddr root, out PhysAddr program)
        {
            program = root;
            return false;
        }

        public static void DestroyUserHalf(PhysAddr root, delegate*<ulong, ulong, void> freeLeaf)
        {
            if (s_mode == SvPageTable.ModeSv48)
                PageTableEditor<Sv48PageTableFormat>.DestroyUserHalf(s_memory, root, UserRootEntries, freeLeaf);
            else
                PageTableEditor<Sv39PageTableFormat>.DestroyUserHalf(s_memory, root, UserRootEntries, freeLeaf);
        }

        public static int AsidCount => s_asidCount;

        // Always drops the space's own entries: without Svvptc a PTE made valid since this hart last ran the space
        // needs an SFENCE.VMA before the walker must see it (privileged spec, "Virtual Address Translation
        // Process"), and the kernel does not track which spaces changed. The kernel's global entries stay.
        public static void ActivateUser(PhysAddr root, int asid, bool flush)
        {
            Instructions.SatpWrite((s_mode << ModeShift) | ((ulong)asid << AsidShift) | (root.Value >> 12));
            Instructions.FenceAsid((ulong)asid);
        }

        public static void ActivateKernelOnly() => Instructions.SatpWrite(s_kernelSatp);

        public static void InvalidateAsidLocal(int asid) => Instructions.FenceAsid((ulong)asid);

        public static void InvalidateAsidEverywhere(int asid) => InvalidateAsidLocal(asid);

        // Zifencei (#116): the writing hart fences its stores, then every hart executes its own fence.i.
        public static void CleanInstructions(ulong address, ulong bytes) => System.Threading.Interlocked.MemoryBarrier();

        public static void SynchroniseInstructions() => Instructions.FenceInstructions();

        public static bool SynchronisesInstructionsEverywhere => false;
    }
}
