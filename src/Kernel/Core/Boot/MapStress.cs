using DotKernel.Core.Debug;
using DotKernel.Core.Mm;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Boot
{
    // The map-stress test scenario (M2 exit): maps thousands of fresh frames into the kernel's tables,
    // checks every mapping in both directions, unmaps them all and gives the frames back, then checks
    // that no frame leaked, page tables included.
    internal static unsafe class MapStress
    {
        // A scratch range for this test only: 1 GiB below the device window, above the direct map, and canonical
        // in x64 4-level paging, arm64's TTBR1 half and riscv64 Sv39 and Sv48.
        private const ulong ScratchBase = 0xFFFF_FFFF_0000_0000;
        private const ulong LargeScratch = ScratchBase + 0x2000_0000;
        private const ulong PageBytes = 4096;
        private const ulong LargeFrames = 512;
        private const ulong Pages = 4096;
        private const ulong Pattern = 0x5A5A_5A5A_0000_0000;

        public static void Run()
        {
            var root = KernelAddressSpace.Root;
            var before = PhysicalMemory.FreeFrames;
            var flags = PageFlags.Read | PageFlags.Write;

            for (ulong i = 0; i < Pages; i++)
            {
                var frame = PhysicalMemory.Allocate();
                if (HalMmu.Map(root, Page(i), frame, flags, PageSize.Size4K) != MapResult.Mapped)
                    Fail("a 4 KiB page could not be mapped");
                *(ulong*)Page(i).Value = Pattern | i;
            }

            var large = PhysicalMemory.AllocateContiguous(LargeFrames, LargeFrames);
            if (HalMmu.Map(root, new VirtAddr(LargeScratch), large, flags, PageSize.Size2M) != MapResult.Mapped)
                Fail("a 2 MiB page could not be mapped");
            for (ulong i = 0; i < LargeFrames; i++)
                *(ulong*)(LargeScratch + i * PageBytes) = Pattern | (Pages + i);

            // Each page reads back through the direct map what was written through the new mapping.
            for (ulong i = 0; i < Pages; i++)
            {
                if (!HalMmu.Translate(root, Page(i), out var frame, out var found, out var size)
                    || size != PageSize.Size4K || (found & PageFlags.Write) == 0 || *PhysicalMemory.Map(frame) != (Pattern | i))
                    Fail("a 4 KiB page does not hold what was written through it");
            }

            for (ulong i = 0; i < LargeFrames; i++)
            {
                if (*PhysicalMemory.Map(PhysAddr.FromFrame(large.FrameNumber + i)) != (Pattern | (Pages + i)))
                    Fail("the 2 MiB page does not hold what was written through it");
            }

            for (ulong i = 0; i < Pages; i++)
            {
                HalMmu.Translate(root, Page(i), out var frame, out _, out _);
                if (HalMmu.Unmap(root, Page(i), PageSize.Size4K) != UnmapResult.Unmapped)
                    Fail("a 4 KiB page could not be unmapped");
                HalMmu.InvalidateLocal(Page(i));
                if (HalMmu.Translate(root, Page(i), out _, out _, out _))
                    Fail("an unmapped page still translates");
                PhysicalMemory.Free(frame);
            }

            if (HalMmu.Unmap(root, new VirtAddr(LargeScratch), PageSize.Size2M) != UnmapResult.Unmapped)
                Fail("the 2 MiB page could not be unmapped");
            HalMmu.InvalidateLocal(new VirtAddr(LargeScratch));
            for (ulong i = 0; i < LargeFrames; i++)
                PhysicalMemory.Free(PhysAddr.FromFrame(large.FrameNumber + i));

            if (PhysicalMemory.FreeFrames != before)
                Fail("frames leaked: data frames or page tables were not all returned");

            KernelLog.Write("map stress: ");
            KernelLog.WriteDecimal(Pages + 1);
            KernelLog.WriteLine(" pages mapped and unmapped");
            KernelStop.Succeed();
        }

        private static VirtAddr Page(ulong index) => new(ScratchBase + index * PageBytes);

        private static void Fail(string what)
        {
            KernelLog.Write("boot stopped: map stress: ");
            KernelLog.WriteLine(what);
            KernelStop.Stop(EmulatorExit.Failure);
        }
    }
}
