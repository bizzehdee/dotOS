using DotKernel.Hal.Contracts;
using DotKernel.Hal.Paging;

namespace DotKernel.Hal.X64
{
    internal sealed unsafe class X64Mmu : IHalMmu
    {
        private const uint LeafFeatures = 0x1;
        private const int PatBit = 16;                  // CPUID 1 EDX
        private const uint MsrPat = 0x277;

        // IA32_PAT, entry n in byte n: WB, WT, UC-, UC, WP, WC, UC-, UC. Entries 0-5 are what Limine
        // programs, so no mapping in use changes type; the page-table format relies on 0 (WB), 3 (UC)
        // and 5 (WC). Memory type encodings: Intel SDM Vol. 3A, "Page Attribute Table".
        private const ulong PatLayout = 0x0007_0105_0007_0406;

        private const uint LeafExtendedMax = 0x8000_0000;
        private const uint LeafExtendedFeatures = 0x8000_0001;
        private const int Page1GbBit = 26;              // CPUID 0x80000001 EDX
        private const ulong Cr3AddressMask = 0x000F_FFFF_FFFF_F000;

        // CR3 bit 63 with CR4.PCIDE: keep the new PCID's TLB entries (Intel SDM Vol. 3A, "Mov to CR3").
        private const ulong Cr3NoFlush = 1UL << 63;
        private const int PcidCount = 4096;

        private static PageTableMemory s_memory;
        private static ulong s_kernelRoot;

        private X64Mmu()
        {
        }

        public static string FormatName => "x86-64 4-level";

        public static PhysAddr CurrentRoot => new(Instructions.ReadCr3() & Cr3AddressMask);

        // Limine enables 4-level paging unless asked for 5-level, which the kernel does not ask for.
        // Programs the PAT, and checks it took, before any mapping that relies on it exists.
        public static bool Initialise(PageTableMemory memory)
        {
            s_memory = memory;
            CpuidResult r;
            Instructions.Cpuid(LeafFeatures, 0, &r);
            var pat = (r.Edx & (1u << PatBit)) != 0;
            X64PageTableFormat.PageAttributeTable = pat;
            if (pat)
            {
                Instructions.WriteMsr(MsrPat, PatLayout);
                if (Instructions.ReadMsr(MsrPat) != PatLayout)
                    return false;
            }

            Instructions.Cpuid(LeafExtendedMax, 0, &r);
            var gigabytePages = false;
            if (r.Eax >= LeafExtendedFeatures)
            {
                Instructions.Cpuid(LeafExtendedFeatures, 0, &r);
                gigabytePages = (r.Edx & (1u << Page1GbBit)) != 0;
            }

            X64PageTableFormat.GigabytePages = gigabytePages;
            return true;
        }

        public static bool SupportsPageSize(PageSize size) => size != PageSize.Size1G || X64PageTableFormat.GigabytePages;

        public static bool TryCreateRoot(out PhysAddr root) => PageTableEditor<X64PageTableFormat>.TryCreateRoot(s_memory, out root);

        public static MapResult Map(PhysAddr root, VirtAddr virtualAddress, PhysAddr physical, PageFlags flags, PageSize size) =>
            PageTableEditor<X64PageTableFormat>.Map(s_memory, root, virtualAddress, physical, flags, size);

        public static UnmapResult Unmap(PhysAddr root, VirtAddr virtualAddress, PageSize size) =>
            PageTableEditor<X64PageTableFormat>.Unmap(s_memory, root, virtualAddress, size);

        public static bool Translate(PhysAddr root, VirtAddr virtualAddress, out PhysAddr physical, out PageFlags flags, out PageSize size) =>
            PageTableEditor<X64PageTableFormat>.Translate(s_memory, root, virtualAddress, out physical, out flags, out size);

        public static void Activate(PhysAddr root) => Instructions.SwitchPageTables(root.Value);

        public static void InvalidateLocal(VirtAddr virtualAddress) => Instructions.InvalidatePage(virtualAddress.Value);

        // The lower half of 4-level paging: bit 47 clear.
        public static ulong UserLimit => 1UL << 47;

        public static int UserRootEntries => 256;

        public static bool PrepareKernelRoot(PhysAddr kernelRoot)
        {
            s_kernelRoot = kernelRoot.Value;
            return PageTableEditor<X64PageTableFormat>.FillKernelHalf(s_memory, kernelRoot);
        }

        public static bool TryCreateUserRoot(PhysAddr kernelRoot, out PhysAddr root)
        {
            if (!PageTableEditor<X64PageTableFormat>.TryCreateRoot(s_memory, out root))
                return false;
            PageTableEditor<X64PageTableFormat>.CopyKernelHalf(s_memory, kernelRoot, root);
            return true;
        }

        public static void DestroyUserHalf(PhysAddr root, delegate*<ulong, ulong, void> freeLeaf) =>
            PageTableEditor<X64PageTableFormat>.DestroyUserHalf(s_memory, root, UserRootEntries, freeLeaf);

        public static int AsidCount => X64Cpu.PcidEnabled ? PcidCount : 1;

        // Without PCIDs a CR3 load drops every non-global entry, so the flush request is moot.
        public static void ActivateUser(PhysAddr root, int asid, bool flush)
        {
            if (!X64Cpu.PcidEnabled)
            {
                Instructions.WriteCr3(root.Value);
                return;
            }

            Instructions.WriteCr3(root.Value | (uint)asid | (flush ? 0 : Cr3NoFlush));
        }

        // The kernel's root, PCID 0. Its user half is empty, so no user address can be reached through it.
        public static void ActivateKernelOnly() =>
            Instructions.WriteCr3(s_kernelRoot | (X64Cpu.PcidEnabled ? Cr3NoFlush : 0));

        // INVPCID type 1 drops one PCID's non-global entries; without PCIDs, reloading CR3 drops them all.
        public static void InvalidateAsidLocal(int asid)
        {
            if (X64Cpu.PcidEnabled)
                Instructions.InvalidatePcid((ulong)asid);
            else
                Instructions.WriteCr3(Instructions.ReadCr3());
        }

        public static void InvalidateAsidEverywhere(int asid) => InvalidateAsidLocal(asid);

        // Instruction fetch is coherent with stores, and a CPU serialises on its way to user mode (IRETQ, CR3 writes).
        public static void CleanInstructions(ulong address, ulong bytes)
        {
        }

        public static void SynchroniseInstructions()
        {
        }

        public static bool SynchronisesInstructionsEverywhere => true;

        // The PAT is a per-CPU MSR (#24).
        public static void InitialiseCpu()
        {
            if (X64PageTableFormat.PageAttributeTable)
                Instructions.WriteMsr(MsrPat, PatLayout);
        }

        // x64 has no broadcast invalidation: the kernel sends each CPU an IPI.
        public static bool InvalidatesEverywhere => false;

        public static void InvalidateEverywhere(VirtAddr virtualAddress) => InvalidateLocal(virtualAddress);
    }
}
