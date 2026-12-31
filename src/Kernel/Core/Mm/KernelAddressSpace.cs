using DotKernel.Core.Debug;
using DotKernel.Core.Sync;
using DotKernel.Hal;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;
using DotKernel.Core.Caps;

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

        // Where MapDevice puts device registers: 1 GiB below the top 2 GiB, all of which is for the kernel's image (#105),
        // and canonical in every page-table format.
        public const ulong DeviceWindowBase = 0xFFFF_FFFF_4000_0000;
        private const ulong DeviceWindowSize = 254UL * 1024 * 1024;

        /// <summary>The 2 MiB after the device window: a page for each CPU, for <see cref="PhysicalAccess"/> (#63).</summary>
        public const ulong OwnPagesBase = DeviceWindowBase + DeviceWindowSize;

        private static ulong s_imagePages;
        private static ulong s_pages1G;
        private static ulong s_pages2M;
        private static ulong s_pages4K;
        private static ulong s_directMapBytes;
        private static ulong s_framebufferBytes;
        private static ulong s_framebufferPagesSkipped;
        private static ulong s_deviceNext = DeviceWindowBase;

        // Held for every change to the kernel's tables after the switch: threads can be preempted (#23) and
        // two edits could otherwise allocate the same missing table. Taken before PhysicalMemory's lock.
        private static SpinLock s_lock;

        // The first framebuffer's physical address, or 0 if the memory map has none. Kept because the
        // memory map itself is in reclaimed memory once the switch is done.
        public static PhysAddr FirstFramebuffer { get; private set; }

        // The root of the kernel's tables, active once SwitchFromBootLoader returns.
        public static PhysAddr Root { get; private set; }

        public static void SwitchFromBootLoader(Requests* requests, ImageLayout* layout)
        {
            if (!HalMmu.Initialise(TableMemory))
                Stop("the boot loader's paging mode is not one this kernel handles");

            var bootRoot = HalMmu.CurrentRoot;
            if (!HalMmu.TryCreateRoot(out var root))
                Stop("no frame for the root table");

            MapImage(root, bootRoot, layout->TextStart, layout->TextEnd, PageFlags.Read | PageFlags.Execute);
            MapImage(root, bootRoot, layout->ReadOnlyStart, layout->ReadOnlyEnd, PageFlags.Read);
            // The writable segment starts with the page of values set once before this switch (the stack
            // cookie), which the kernel's tables map read-only (common.ld).
            MapImage(root, bootRoot, layout->ReadOnlyAfterBootStart, layout->ReadOnlyAfterBootEnd, PageFlags.Read);
            MapWritableSegment(root, bootRoot, layout);
            MapDirectMap(root, requests->MemoryMap.Response);
            MapFramebuffers(root, requests->MemoryMap.Response);

            // User roots copy the kernel's top-level entries (x64, riscv64; #29), so every one exists from now on.
            if (!HalMmu.PrepareKernelRoot(root))
                Stop("no frames for the kernel's top-level tables");

            HalMmu.Activate(root);
            Root = root;
        }

        // Every kernel mapping is global (#29): the same in every address space, so switching between user address
        // spaces keeps it in the TLB.
        private static MapResult MapGlobal(PhysAddr root, VirtAddr address, PhysAddr frame, PageFlags flags, PageSize size) =>
            HalMmu.Map(root, address, frame, flags | PageFlags.Global, size);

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
            KernelLog.Write(" 4 KiB pages, framebuffer ");
            KernelLog.WriteSize(s_framebufferBytes);
            KernelLog.WriteLine(" write-combining");
            if (s_framebufferPagesSkipped != 0)
            {
                KernelLog.Write("page tables: ");
                KernelLog.WriteDecimal(s_framebufferPagesSkipped);
                KernelLog.WriteLine(" framebuffer pages were already mapped as other memory and keep that mapping");
            }
        }

        // Maps device registers at physical [physical, physical + bytes) into the device window, uncached
        // and never executable (PageFlags.CacheDevice), and returns where the first byte is. Panics when
        // the window is full: device mappings are few and made at start-up.
        public static VirtAddr MapDevice(PhysAddr physical, ulong bytes)
        {
            var first = physical.Value & ~(PageSize4K - 1);
            var end = (physical.Value + bytes + PageSize4K - 1) & ~(PageSize4K - 1);
            var pages = (end - first) / PageSize4K;
            if (bytes == 0 || pages > (DeviceWindowBase + DeviceWindowSize - s_deviceNext) / PageSize4K)
                Panic.Now("device window full");

            var state = SpinLock.Acquire(ref s_lock);
            var start = s_deviceNext;
            s_deviceNext += pages * PageSize4K;
            for (ulong i = 0; i < pages; i++)
            {
                var result = MapGlobal(Root, new VirtAddr(start + i * PageSize4K), new PhysAddr(first + i * PageSize4K),
                    PageFlags.Read | PageFlags.Write | PageFlags.CacheDevice, PageSize.Size4K);
                if (result != MapResult.Mapped)
                    Panic.Now("could not map device memory");
            }

            SpinLock.Release(ref s_lock, state);
            Hardware.HardwareRegistry.ReserveKernelMmio(first, pages * PageSize4K);     // never carved for a driver (#54)
            return new VirtAddr(start + (physical.Value - first));
        }

        /// <summary>Maps one 4 KiB page into the kernel's tables, never executable unless the flags say so.</summary>
        public static MapResult Map(VirtAddr address, PhysAddr frame, PageFlags flags)
        {
            var state = SpinLock.Acquire(ref s_lock);
            var result = MapGlobal(Root, address, frame, flags, PageSize.Size4K);
            SpinLock.Release(ref s_lock, state);
            return result;
        }

        /// <summary>
        /// Removes <paramref name="pages"/> 4 KiB pages from <paramref name="start"/> in the kernel's tables,
        /// writing the frame each mapped to <paramref name="frames"/>, and returns once no CPU's TLB holds them
        /// (<see cref="TlbShootdown"/>), so the caller may then free the frames and reuse the addresses. Panics
        /// if a page is not mapped. Called with no lock held: the shootdown waits for other CPUs.
        /// </summary>
        public static void Unmap(VirtAddr start, ulong pages, PhysAddr* frames)
        {
            var state = SpinLock.Acquire(ref s_lock);
            for (ulong i = 0; i < pages; i++)
            {
                var address = new VirtAddr(start.Value + i * PageSize4K);
                if (!HalMmu.Translate(Root, address, out var frame, out _, out _))
                    Panic.Now("unmapped a kernel page that is not mapped");
                HalMmu.Unmap(Root, address, PageSize.Size4K);
                frames[i] = frame;
            }

            SpinLock.Release(ref s_lock, state);
            TlbShootdown.Invalidate(start.Value, pages);
        }

        /// <summary>
        /// Removes a page that only this CPU used, with interrupts masked throughout (#63): no other CPU's TLB can matter,
        /// except where one instruction reaches them all anyway.
        /// </summary>
        public static void UnmapOwn(VirtAddr page)
        {
            var state = SpinLock.Acquire(ref s_lock);
            HalMmu.Unmap(Root, page, PageSize.Size4K);
            SpinLock.Release(ref s_lock, state);
            if (HalMmu.InvalidatesEverywhere)
                HalMmu.InvalidateEverywhere(page);
            else
                HalMmu.InvalidateLocal(page);
        }

        // .data and .bss, read-write, except the guards below the boot and emergency stacks, which stay
        // unmapped so an overflow faults (Hal/Common/BootStack.S puts the emergency stack after the boot one).
        private static void MapWritableSegment(PhysAddr root, PhysAddr bootRoot, ImageLayout* layout)
        {
            var bootGuard = layout->BootStackBase - KernelStacks.StackBytes;
            var emergencyGuard = layout->EmergencyStackBase - KernelStacks.StackBytes;
            if (bootGuard < layout->ReadOnlyAfterBootEnd || emergencyGuard < layout->BootStackTop || layout->EmergencyStackTop > layout->WritableEnd)
                Stop("the boot and emergency stacks are not where the image layout expects them");

            var flags = PageFlags.Read | PageFlags.Write;
            MapImage(root, bootRoot, layout->ReadOnlyAfterBootEnd, bootGuard, flags);
            MapImage(root, bootRoot, layout->BootStackBase, emergencyGuard, flags);
            MapImage(root, bootRoot, layout->EmergencyStackBase, layout->WritableEnd, flags);
        }

        // Maps [start, end) of the image, each page to the frame Limine loaded it into.
        private static void MapImage(PhysAddr root, PhysAddr bootRoot, ulong start, ulong end, PageFlags flags)
        {
            for (var page = start & ~(PageSize4K - 1); page < end; page += PageSize4K)
            {
                if (!HalMmu.Translate(bootRoot, new VirtAddr(page), out var physical, out _, out _))
                    Stop("a kernel page is not mapped by the boot loader");
                var frame = new PhysAddr(physical.Value & ~(PageSize4K - 1));
                if (MapGlobal(root, new VirtAddr(page), frame, flags, PageSize.Size4K) != MapResult.Mapped)
                    Stop("could not map the kernel image");
                s_imagePages++;
            }
        }

        // The regions Limine's direct map covers, minus the framebuffer (MapFramebuffers maps it with its
        // own cache mode): rounded out to pages, merged where they touch or overlap (Limine sorts the entries by
        // base; non-usable ones may overlap), and mapped with the largest pages their alignment allows. Every
        // page is no-execute. The kernel image (ExecutableAndModules) is mapped read-only, in a pass of its
        // own: a writable alias of its pages would let code be changed and then run through the image mapping,
        // defeating W^X (#112).
        private static void MapDirectMap(PhysAddr root, MemoryMapResponse* map)
        {
            MapDirectPass(root, map, image: false, PageFlags.Read | PageFlags.Write);
            MapDirectPass(root, map, image: true, PageFlags.Read);
        }

        private static void MapDirectPass(PhysAddr root, MemoryMapResponse* map, bool image, PageFlags flags)
        {
            ulong rangeStart = 0;
            ulong rangeEnd = 0;
            for (ulong i = 0; i < map->EntryCount; i++)
            {
                var entry = map->Entries[i];
                if (entry == null || entry->Length == 0 || !InDirectMap(entry->Type))
                    continue;
                if ((entry->Type == MemoryMapEntryType.ExecutableAndModules) != image)
                    continue;

                var start = entry->Base & ~(PageSize4K - 1);
                var end = (entry->Base + entry->Length + PageSize4K - 1) & ~(PageSize4K - 1);
                if (rangeEnd != 0 && start <= rangeEnd)
                {
                    if (end > rangeEnd)
                        rangeEnd = end;
                    continue;
                }

                MapDirectRange(root, rangeStart, rangeEnd, flags);
                rangeStart = start;
                rangeEnd = end;
            }

            MapDirectRange(root, rangeStart, rangeEnd, flags);
        }

        // Framebuffers at their direct-map addresses, where Limine's pointers to them already point, so
        // the boot loader's framebuffer address stays usable. Write-combining: writes are gathered, not
        // cached. Limine trims every other entry off a framebuffer's pages; a page mapped already anyway
        // keeps its mapping and is counted.
        private static void MapFramebuffers(PhysAddr root, MemoryMapResponse* map)
        {
            var offset = PhysicalMemory.DirectMapOffset;
            var flags = PageFlags.Read | PageFlags.Write | PageFlags.CacheWriteCombining;
            for (ulong i = 0; i < map->EntryCount; i++)
            {
                var entry = map->Entries[i];
                if (entry == null || entry->Length == 0 || entry->Type != MemoryMapEntryType.Framebuffer)
                    continue;

                var start = entry->Base & ~(PageSize4K - 1);
                var end = (entry->Base + entry->Length + PageSize4K - 1) & ~(PageSize4K - 1);
                if (FirstFramebuffer.Value == 0)
                    FirstFramebuffer = new PhysAddr(start);
                for (var page = start; page < end; page += PageSize4K)
                {
                    var result = MapGlobal(root, new VirtAddr(offset + page), new PhysAddr(page), flags, PageSize.Size4K);
                    if (result == MapResult.Mapped)
                        s_framebufferBytes += PageSize4K;
                    else if (result == MapResult.AlreadyMapped)
                        s_framebufferPagesSkipped++;
                    else
                        Stop("could not map a framebuffer");
                }
            }
        }

        private static void MapDirectRange(PhysAddr root, ulong start, ulong end, PageFlags flags)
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

                var result = MapGlobal(root, new VirtAddr(virtualAddress), new PhysAddr(physical), flags, size);
                // A writable range that shares a page with the image would leave that page writable.
                if (result == MapResult.AlreadyMapped && (flags & PageFlags.Write) == 0)
                    Stop("a kernel image page shares a page with other memory");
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

        // Page-table frames, which PhysicalMemory hands out zeroed; 0 when none is left, or when the user address space
        // being edited has no quota left for one (#38, TableCharge).
        private static ulong AllocateTableFrame()
        {
            var quota = TableCharge.Current;
            if (quota != null && !quota.TryCharge(Charges.PageBytes, 0))
                return 0;
            if (PhysicalMemory.TryAllocate(TableCharge.Node, out var frame))
                return frame.Value;
            quota?.Refund(Charges.PageBytes, 0);
            return 0;
        }

        private static void FreeTableFrame(ulong physical)
        {
            TableCharge.Current?.Refund(Charges.PageBytes, 0);
            if (!TableCharge.TryHold(TableMemory, physical))
                PhysicalMemory.Free(new PhysAddr(physical));
        }

        /// <summary>Gives back tables that were kept while CPUs could still go through them (#240).</summary>
        public static void FreeTables(HeldTables tables) =>
            tables.Free(new PageTableMemory(PhysicalMemory.DirectMapOffset, null, &FreeHeldFrame));

        // Refunded already. Interrupts may be on here, so this looks at nothing that belongs to a CPU.
        private static void FreeHeldFrame(ulong physical) => PhysicalMemory.Free(new PhysAddr(physical));

        private static PageTableMemory TableMemory => new(PhysicalMemory.DirectMapOffset, &AllocateTableFrame, &FreeTableFrame, &AllocateTablePair);

        // Only for the roots of an address space, which are part of its process's charge.
        private static ulong AllocateTablePair() =>
            PhysicalMemory.TryAllocateContiguousFor(FrameOwner.Kernel, TableCharge.Node, 2, out var frames) ? frames.Value : 0;

        private static void Stop(string reason)
        {
            KernelLog.Write("boot stopped: page tables: ");
            KernelLog.WriteLine(reason);
            KernelStop.Stop(EmulatorExit.Failure);
        }
    }
}
