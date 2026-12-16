using DotKernel.Hal.Contracts;
using DotKernel.Hal.Paging;

namespace DotKernel.Hal.X64
{
    internal sealed unsafe class X64Mmu : IHalMmu
    {
        private const uint LeafExtendedMax = 0x8000_0000;
        private const uint LeafExtendedFeatures = 0x8000_0001;
        private const int Page1GbBit = 26;              // CPUID 0x80000001 EDX
        private const ulong Cr3AddressMask = 0x000F_FFFF_FFFF_F000;

        private static PageTableMemory s_memory;

        private X64Mmu()
        {
        }

        public static string FormatName => "x86-64 4-level";

        public static PhysAddr CurrentRoot => new(Instructions.ReadCr3() & Cr3AddressMask);

        // Limine enables 4-level paging unless asked for 5-level, which the kernel does not ask for.
        public static bool Initialise(PageTableMemory memory)
        {
            s_memory = memory;
            CpuidResult r;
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
    }
}
