using DotKernel.Core.Debug;
using DotKernel.Hal;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;

namespace DotKernel.Core.Mm
{
    // The kernel's own page tables (plan M2), replacing Limine's: the image mapped per section with W^X
    // permissions, and the higher-half direct map at Limine's offset, read-write and never executable
    // (Limine's is executable too), in the largest pages each range allows. After the switch nothing
    // refers to Limine's tables any more, so bootloader-reclaimable memory can be reclaimed.
    internal static unsafe class KernelAddressSpace
    {
        private const ulong PageSize4K = 4096;
        private const ulong PageSize2M = 2UL * 1024 * 1024;
        private const ulong PageSize1G = 1024UL * 1024 * 1024;

        private static ulong s_imagePages;
        private static ulong s_pages1G;
        private static ulong s_pages2M;
        private static ulong s_pages4K;
        private static ulong s_directMapBytes;

        // The root of the kernel's tables, active once SwitchFromBootLoader returns.
        public static PhysAddr Root { get; private set; }

        public static void SwitchFromBootLoader(Requests* requests, ImageLayout* layout)
        {
            var memory = new PageTableMemory(PhysicalMemory.DirectMapOffset, &AllocateTableFrame, &FreeTableFrame);
            if (!HalMmu.Initialise(memory))
                Stop("the boot loader's paging mode is not one this kernel handles");

            var bootRoot = HalMmu.CurrentRoot;
            if (!HalMmu.TryCreateRoot(out var root))
                Stop("no frame for the root table");

            MapImage(root, bootRoot, layout->TextStart, layout->TextEnd, PageFlags.Read | PageFlags.Execute);
            MapImage(root, bootRoot, layout->ReadOnlyStart, layout->ReadOnlyEnd, PageFlags.Read);
            MapImage(root, bootRoot, layout->WritableStart, layout->WritableEnd, PageFlags.Read | PageFlags.Write);
            MapDirectMap(root, requests->MemoryMap.Response);

            HalMmu.Activate(root);
            Root = root;
        }

        // "page tables: <format>, kernel image <n> pages, direct map <size> in <a> 1 GiB + <b> 2 MiB + <c> 4 KiB pages"
        public static void WriteReport()
        {
            KernelLog.Write("page tables: ");
            KernelLog.Write(HalMmu.FormatName);
            KernelLog.Write(", kernel image ");
            KernelLog.WriteDecimal(s_imagePages);
            KernelLog.Write(" pages, direct map ");
            KernelLog.WriteSize(s_directMapBytes);
            KernelLog.Write(" in ");
            KernelLog.WriteDecimal(s_pages1G);
            KernelLog.Write(" 1 GiB + ");
            KernelLog.WriteDecimal(s_pages2M);
            KernelLog.Write(" 2 MiB + ");
            KernelLog.WriteDecimal(s_pages4K);
            KernelLog.WriteLine(" 4 KiB pages");
        }

        // Maps [start, end) of the image, each page to the frame Limine loaded it into.
        private static void MapImage(PhysAddr root, PhysAddr bootRoot, ulong start, ulong end, PageFlags flags)
        {
            for (var page = start & ~(PageSize4K - 1); page < end; page += PageSize4K)
            {
                if (!HalMmu.Translate(bootRoot, new VirtAddr(page), out var physical, out _, out _))
                    Stop("a kernel page is not mapped by the boot loader");
                var frame = new PhysAddr(physical.Value & ~(PageSize4K - 1));
                if (HalMmu.Map(root, new VirtAddr(page), frame, flags, PageSize.Size4K) != MapResult.Mapped)
                    Stop("could not map the kernel image");
                s_imagePages++;
            }
        }

        // The regions Limine's direct map covers, minus the framebuffer (mapped with its own cache mode in
        // M2 #14): rounded out to pages, merged where they touch or overlap (Limine sorts the entries by
        // base; non-usable ones may overlap), and mapped with the largest pages their alignment allows.
        private static void MapDirectMap(PhysAddr root, MemoryMapResponse* map)
        {
            ulong rangeStart = 0;
            ulong rangeEnd = 0;
            for (ulong i = 0; i < map->EntryCount; i++)
            {
                var entry = map->Entries[i];
                if (entry == null || entry->Length == 0 || !InDirectMap(entry->Type))
                    continue;

                var start = entry->Base & ~(PageSize4K - 1);
                var end = (entry->Base + entry->Length + PageSize4K - 1) & ~(PageSize4K - 1);
                if (rangeEnd != 0 && start <= rangeEnd)
                {
                    if (end > rangeEnd)
                        rangeEnd = end;
                    continue;
                }

                MapDirectRange(root, rangeStart, rangeEnd);
                rangeStart = start;
                rangeEnd = end;
            }

            MapDirectRange(root, rangeStart, rangeEnd);
        }

        private static void MapDirectRange(PhysAddr root, ulong start, ulong end)
        {
            var offset = PhysicalMemory.DirectMapOffset;
            var physical = start;
            while (physical < end)
            {
                var remaining = end - physical;
                var virtualAddress = offset + physical;
                PageSize size;
                ulong bytes;
                if (Fits(physical, virtualAddress, remaining, PageSize1G) && HalMmu.SupportsPageSize(PageSize.Size1G))
                {
                    size = PageSize.Size1G;
                    bytes = PageSize1G;
                    s_pages1G++;
                }
                else if (Fits(physical, virtualAddress, remaining, PageSize2M))
                {
                    size = PageSize.Size2M;
                    bytes = PageSize2M;
                    s_pages2M++;
                }
                else
                {
                    size = PageSize.Size4K;
                    bytes = PageSize4K;
                    s_pages4K++;
                }

                var result = HalMmu.Map(root, new VirtAddr(virtualAddress), new PhysAddr(physical), PageFlags.Read | PageFlags.Write, size);
                if (result != MapResult.Mapped)
                    Stop("could not map the direct map");
                s_directMapBytes += bytes;
                physical += bytes;
            }
        }

        private static bool Fits(ulong physical, ulong virtualAddress, ulong remaining, ulong pageBytes) =>
            remaining >= pageBytes && (physical & (pageBytes - 1)) == 0 && (virtualAddress & (pageBytes - 1)) == 0;

        // What Limine's direct map holds at base revision 6, except the framebuffer: RAM, the kernel's
        // own file (the panic reads its symbol table there), and the ACPI tables.
        private static bool InDirectMap(MemoryMapEntryType type) => type switch
        {
            MemoryMapEntryType.Usable => true,
            MemoryMapEntryType.BootloaderReclaimable => true,
            MemoryMapEntryType.ExecutableAndModules => true,
            MemoryMapEntryType.AcpiReclaimable => true,
            MemoryMapEntryType.AcpiNvs => true,
            MemoryMapEntryType.ReservedMapped => true,
            _ => false,
        };

        // Page-table frames, zeroed through the direct map; 0 when none is left.
        private static ulong AllocateTableFrame()
        {
            if (!PhysicalMemory.TryAllocate(out var frame))
                return 0;
            var words = PhysicalMemory.Map(frame);
            for (var i = 0; i < 512; i++)
                words[i] = 0;
            return frame.Value;
        }

        private static void FreeTableFrame(ulong physical) => PhysicalMemory.Free(new PhysAddr(physical));

        private static void Stop(string reason)
        {
            KernelLog.Write("boot stopped: page tables: ");
            KernelLog.WriteLine(reason);
            KernelStop.Stop(EmulatorExit.Failure);
        }
    }
}
