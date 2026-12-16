using DotKernel.Core.Debug;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;

namespace DotKernel.Core.Mm
{
    // The kernel's one frame allocator, and what the kernel does when it is misused: running out of
    // frames panics (plan §21, "Kernel out of memory"), and so does freeing a frame twice or one it does
    // not manage. The Try variants are for the few callers that can fail gracefully.
    internal static unsafe class PhysicalMemory
    {
        private static FrameAllocator s_allocator;

        // Where the higher-half direct map shows physical memory.
        public static ulong DirectMapOffset { get; private set; }

        public static ulong FreeFrames => s_allocator.FreeFrames;

        // Frames the allocator covers, from 0 to the highest usable one: the direct map's RAM extent.
        public static ulong FrameCount => s_allocator.FrameCount;

        public static void Initialise(Requests* requests)
        {
            var hhdm = requests->Hhdm.Response;
            if (hhdm == null)
                Stop("no direct map");

            DirectMapOffset = hhdm->Offset;
            if (!FrameAllocator.TryInitialise(requests->MemoryMap.Response, DirectMapOffset, out s_allocator, out var failure))
                Stop(FailureName(failure));
        }

        // "frames: <free> free of <managed> (<size>), <size> reclaimable later"
        public static void WriteReport()
        {
            KernelLog.Write("frames: ");
            KernelLog.WriteDecimal(s_allocator.FreeFrames);
            KernelLog.Write(" free of ");
            KernelLog.WriteDecimal(s_allocator.ManagedFrames);
            KernelLog.Write(" (");
            KernelLog.WriteSize(s_allocator.ManagedFrames * PhysAddr.FrameSize);
            KernelLog.Write("), ");
            KernelLog.WriteSize(s_allocator.ReclaimablePendingFrames * PhysAddr.FrameSize);
            KernelLog.WriteLine(" reclaimable later");
            if (s_allocator.EntriesSkipped != 0)
            {
                KernelLog.Write("frames: ");
                KernelLog.WriteDecimal(s_allocator.EntriesSkipped);
                KernelLog.WriteLine(" memory map entries refused (misaligned or overlapping)");
            }

            if (s_allocator.ReclaimableRangesDropped != 0)
            {
                KernelLog.Write("frames: ");
                KernelLog.WriteDecimal(s_allocator.ReclaimableRangesDropped);
                KernelLog.WriteLine(" reclaimable ranges beyond the limit stay in use");
            }
        }

        public static PhysAddr Allocate()
        {
            if (!s_allocator.TryAllocate(out var address))
                Panic.Now("out of physical memory");
            return address;
        }

        public static bool TryAllocate(out PhysAddr address) => s_allocator.TryAllocate(out address);

        public static PhysAddr AllocateContiguous(ulong count, ulong alignmentFrames)
        {
            if (!s_allocator.TryAllocateContiguous(count, alignmentFrames, out var address))
                Panic.Now("out of contiguous physical memory");
            return address;
        }

        public static bool TryAllocateContiguous(ulong count, ulong alignmentFrames, out PhysAddr address) =>
            s_allocator.TryAllocateContiguous(count, alignmentFrames, out address);

        public static void Free(PhysAddr address)
        {
            switch (s_allocator.Free(address))
            {
                case FrameFreeResult.AlreadyFree:
                    Panic.Now("frame freed twice");
                    break;
                case FrameFreeResult.OutOfRange:
                    Panic.Now("freed a frame the allocator does not manage");
                    break;
            }
        }

        // The memory Limine used: its page tables, responses and the device tree. Called once nothing
        // reads them any more (M2 #13, after the switch to the kernel's own page tables).
        public static void ReclaimBootloaderMemory() => s_allocator.ReclaimBootloaderMemory();

        // A frame's contents, through the direct map.
        public static ulong* Map(PhysAddr address) => (ulong*)(DirectMapOffset + address.Value);

        private static void Stop(string reason)
        {
            KernelLog.Write("boot stopped: no usable memory: ");
            KernelLog.WriteLine(reason);
            KernelStop.Stop(EmulatorExit.Failure);
        }

        private static string FailureName(FrameAllocatorFailure failure) => failure switch
        {
            FrameAllocatorFailure.NoMemoryMap => "no memory map",
            FrameAllocatorFailure.NoUsableMemory => "no usable entry in the memory map",
            FrameAllocatorFailure.NoRoomForBitmap => "no usable entry large enough for the frame bitmap",
            _ => "unknown",
        };
    }
}
