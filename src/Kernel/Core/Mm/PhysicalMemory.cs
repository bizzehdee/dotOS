using DotKernel.Core.Debug;
using DotKernel.Core.Sync;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;

namespace DotKernel.Core.Mm
{
    // The kernel's one frame allocator, and what the kernel does when it is misused: running out of
    // frames panics (plan §21, "Kernel out of memory"), and so does freeing a frame twice, one that is not
    // managed RAM, or one the caller does not own. The Try variants are for the few callers that can fail
    // gracefully. Every free frame is zero (plan P4): free memory is zeroed at start-up and at reclaim,
    // and each frame when it is freed, so a frame handed out is always zero and no data outlives its
    // owner. Every frame the kernel takes for itself is owned by FrameOwner.Kernel.
    internal static unsafe class PhysicalMemory
    {
        private static FrameAllocator s_allocator;

        // Innermost of the memory locks: the heap and page-table locks may be held when it is taken (#23).
        private static SpinLock s_lock;

        // Where the higher-half direct map shows physical memory.
        public static ulong DirectMapOffset { get; private set; }

        public static ulong FreeFrames => s_allocator.FreeFrames;

        /// <summary>The <see cref="HalSmp.LowFrames"/> frames below 1 MiB, zeroed, where a CPU can start (#101). 0 when none are needed or none are free.</summary>
        public static ulong StartFrames { get; private set; }

        /// <summary>Every frame the allocator manages, free or not.</summary>
        public static ulong ManagedFrames => s_allocator.ManagedFrames;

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

            // Firmware and the boot loader leave whatever they left in usable memory.
            for (ulong frame = 0; frame < s_allocator.FrameCount; frame++)
            {
                var address = PhysAddr.FromFrame(frame);
                if (s_allocator.IsFree(address))
                    Zero(address, 1);
            }

            var map = requests->MemoryMap.Response;
            for (ulong i = 0; i < map->EntryCount; i++)
            {
                if (FrameAllocator.IsFirmwareGap(map, i))
                    Zero(new PhysAddr(map->Entries[i]->Base), map->Entries[i]->Length / PhysAddr.FrameSize);
            }

            // Before anybody else can have them.
            if (HalSmp.LowFrames != 0 && s_allocator.TryAllocateBelow(new PhysAddr(1 << 20), HalSmp.LowFrames, FrameOwner.Kernel, out var low))
                StartFrames = low.Value;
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

        // A zeroed frame for the kernel.
        public static PhysAddr Allocate()
        {
            if (!TryAllocate(out var address))
                Panic.Now("out of physical memory");
            return address;
        }

        public static bool TryAllocate(out PhysAddr address) => TryAllocate(HomeNodes.Here, out address);

        /// <summary>A zeroed frame for the kernel, on the NUMA node <paramref name="node"/> if that has one (#103).</summary>
        public static bool TryAllocate(int node, out PhysAddr address)
        {
            var state = SpinLock.Acquire(ref s_lock);
            var found = s_allocator.TryAllocate(FrameOwner.Kernel, node, out address);
            SpinLock.Release(ref s_lock, state);
            return found;
        }

        // Zeroed frames in a row, for the kernel.
        public static PhysAddr AllocateContiguous(ulong count, ulong alignmentFrames)
        {
            if (!TryAllocateContiguous(count, alignmentFrames, out var address))
                Panic.Now("out of contiguous physical memory");
            return address;
        }

        public static bool TryAllocateContiguous(ulong count, ulong alignmentFrames, out PhysAddr address)
        {
            var state = SpinLock.Acquire(ref s_lock);
            var found = s_allocator.TryAllocateContiguous(count, alignmentFrames, FrameOwner.Kernel, HomeNodes.Here, out address);
            SpinLock.Release(ref s_lock, state);
            return found;
        }

        /// <summary>
        /// <paramref name="count"/> physically contiguous zeroed frames for <paramref name="owner"/> (#54: DMA memory for a
        /// process), on <paramref name="node"/> if that has such a run; false when no run that long is free.
        /// </summary>
        public static bool TryAllocateContiguousFor(FrameOwner owner, int node, ulong count, out PhysAddr address)
        {
            var state = SpinLock.Acquire(ref s_lock);
            var found = s_allocator.TryAllocateContiguous(count, 1, owner, node, out address);
            SpinLock.Release(ref s_lock, state);
            return found;
        }

        /// <summary>Before any process: from now on frames can be preferred from one of <paramref name="nodes"/> (#103).</summary>
        public static void SetNodes(in MemoryNodes nodes)
        {
            var state = SpinLock.Acquire(ref s_lock);
            s_allocator.SetNodes(in nodes);
            SpinLock.Release(ref s_lock, state);
        }

        public static void CountOn(int node, out ulong free, out ulong managed)
        {
            var state = SpinLock.Acquire(ref s_lock);
            free = s_allocator.FreeOn(node);
            managed = s_allocator.ManagedOn(node);
            SpinLock.Release(ref s_lock, state);
        }

        /// <summary>The number of the node that <paramref name="address"/> is on, or <see cref="MemoryNodes.None"/>.</summary>
        public static int NodeOf(PhysAddr address)
        {
            var state = SpinLock.Acquire(ref s_lock);
            var node = s_allocator.NodeOf(address);
            SpinLock.Release(ref s_lock, state);
            return node;
        }

        public static int ChooseHome(System.ReadOnlySpan<int> homes, System.ReadOnlySpan<int> cpus)
        {
            var state = SpinLock.Acquire(ref s_lock);
            var node = s_allocator.ChooseHome(homes, cpus);
            SpinLock.Release(ref s_lock, state);
            return node;
        }

        public static FrameOwner OwnerOf(PhysAddr address)
        {
            var state = SpinLock.Acquire(ref s_lock);
            var owner = s_allocator.OwnerOf(address);
            SpinLock.Release(ref s_lock, state);
            return owner;
        }

        /// <summary>
        /// Whether a process holds the frame (#258). Only for a frame that stays mapped in an address space meanwhile, whose lock the
        /// caller holds: it may pass to another process, but is not freed, so its one word in the owner table is read without a lock.
        /// </summary>
        public static bool IsProcessMemory(PhysAddr address) => s_allocator.IsProcessMemory(address);

        /// <summary>A zeroed frame for <paramref name="owner"/>, such as a process (P4, #29), on <paramref name="node"/> if that has one; false when none is left.</summary>
        public static bool TryAllocateFor(FrameOwner owner, int node, out PhysAddr address)
        {
            var state = SpinLock.Acquire(ref s_lock);
            var found = s_allocator.TryAllocate(owner, node, out address);
            SpinLock.Release(ref s_lock, state);
            return found;
        }

        /// <summary>Hands a frame from one owner to another, keeping its contents (#37); false unless <paramref name="from"/> holds it.</summary>
        public static bool Reassign(PhysAddr address, FrameOwner from, FrameOwner to)
        {
            var state = SpinLock.Acquire(ref s_lock);
            var done = s_allocator.Reassign(address, from, to);
            SpinLock.Release(ref s_lock, state);
            return done;
        }

        // Gives back a frame the kernel owns, zeroed first. The owner is checked before the frame is
        // touched, so a refused free never wipes memory that is not the kernel's.
        public static void Free(PhysAddr address) => FreeOwned(address, FrameOwner.Kernel);

        /// <summary>Gives back a frame <paramref name="owner"/> holds, zeroed first; panics if it does not hold it.</summary>
        public static void FreeOwned(PhysAddr address, FrameOwner owner)
        {
            var state = SpinLock.Acquire(ref s_lock);
            var check = s_allocator.CheckFree(address, owner);
            if (check == FrameFreeResult.Freed)
            {
                Zero(address, 1);
                s_allocator.Free(address, owner);
            }

            SpinLock.Release(ref s_lock, state);
            switch (check)
            {
                case FrameFreeResult.Freed:
                    break;
                case FrameFreeResult.AlreadyFree:
                    Panic.Now("frame freed twice");
                    break;
                case FrameFreeResult.NotManaged:
                    Panic.Now("freed a frame that is not RAM the allocator manages");
                    break;
                case FrameFreeResult.NotOwner:
                    Panic.Now("freed a frame its owner does not hold");
                    break;
                default:
                    Panic.Now("freed an address that is not a frame the allocator covers");
                    break;
            }
        }

        // The memory Limine used: its page tables, responses and the device tree. Called once nothing
        // reads them any more (M2 #13, after the switch to the kernel's own page tables). Zeroed first,
        // like every free frame.
        public static void ReclaimBootloaderMemory()
        {
            for (var i = 0; i < s_allocator.ReclaimableRanges; i++)
            {
                s_allocator.GetReclaimableRange(i, out var first, out var frames);
                Zero(first, frames);
            }

            s_allocator.ReclaimBootloaderMemory();
        }

        private static void Zero(PhysAddr first, ulong frames)
        {
            var words = Map(first);
            for (ulong i = 0; i < frames * PhysAddr.FrameSize / sizeof(ulong); i++)
                words[i] = 0;
        }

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
