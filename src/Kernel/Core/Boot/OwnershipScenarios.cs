using DotKernel.Core.Debug;
using DotKernel.Core.Mm;
using DotKernel.Hal;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Boot
{
    // The page-ownership test scenarios (M2 #16). ownership checks that a frame's owner follows it through
    // allocation and freeing, that a freed frame comes back zeroed, that the kernel image's frames are not
    // the allocator's, and that Map refuses write+execute. free-reserved frees a frame of the kernel image,
    // which must panic.
    internal static unsafe class OwnershipScenarios
    {
        // A scratch address for the refused mapping; the map-stress range, unused otherwise.
        private const ulong Scratch = 0xFFFF_FFFF_0000_0000;
        private const ulong Pattern = 0xA5A5_A5A5_A5A5_A5A5;

        public static void Ownership(ImageLayout* layout)
        {
            var frame = PhysicalMemory.Allocate();
            if (!PhysicalMemory.OwnerOf(frame).Is(FrameOwner.Kernel))
                Fail("an allocated frame is not the kernel's");

            var words = PhysicalMemory.Map(frame);
            for (var i = 0; i < 512; i++)
                words[i] = Pattern;
            PhysicalMemory.Free(frame);
            if (PhysicalMemory.OwnerOf(frame).Kind != FrameOwnerKind.Free)
                Fail("a freed frame still has an owner");

            var again = PhysicalMemory.Allocate();
            if (again.Value != frame.Value)
                Fail("the freed frame was not handed out next");
            for (var i = 0; i < 512; i++)
            {
                if (words[i] != 0)
                    Fail("a freed frame was not zeroed");
            }

            if (PhysicalMemory.OwnerOf(ImageFrame(layout)).Kind != FrameOwnerKind.Reserved)
                Fail("a kernel image frame is not reserved");

            var result = HalMmu.Map(KernelAddressSpace.Root, new VirtAddr(Scratch), again,
                PageFlags.Read | PageFlags.Write | PageFlags.Execute, PageSize.Size4K);
            if (result != MapResult.WriteAndExecute || HalMmu.Translate(KernelAddressSpace.Root, new VirtAddr(Scratch), out _, out _, out _))
                Fail("a writable and executable mapping was not refused");
            PhysicalMemory.Free(again);

            KernelLog.WriteLine("ownership: owners tracked, frames zeroed on free, write+execute refused");
            KernelStop.Succeed();
        }

        public static void FreeReserved(ImageLayout* layout)
        {
            var frame = ImageFrame(layout);
            KernelLog.Write("free-reserved: freeing the kernel image frame at ");
            KernelLog.WriteHex(frame.Value, 16);
            KernelLog.WriteLine();
            PhysicalMemory.Free(frame);
            Fail("freeing a reserved frame did not panic");
        }

        // The frame holding the start of the kernel's code.
        private static PhysAddr ImageFrame(ImageLayout* layout)
        {
            if (!HalMmu.Translate(KernelAddressSpace.Root, new VirtAddr(layout->TextStart), out var physical, out _, out _))
                Fail("the kernel image does not translate");
            return new PhysAddr(physical.Value & ~(PhysAddr.FrameSize - 1));
        }

        private static void Fail(string what)
        {
            KernelLog.Write("boot stopped: ownership: ");
            KernelLog.WriteLine(what);
            KernelStop.Stop(EmulatorExit.Failure);
        }
    }
}
