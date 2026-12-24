using DotKernel.Core.Debug;
using DotKernel.Core.Smp;
using DotKernel.Core.Sync;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Mm
{
    // The kernel heap (plan M2, §21): every `new` in the kernel ends here, through Core/Rt/Allocation.cs.
    // Blocks up to 2 KiB come from slab caches: one cache per class, keyed by its MethodTable, so freed
    // memory is only reused for the same type, and one per size class for arrays. Bigger blocks get pages
    // of their own in a virtual window, each followed by an unmapped guard page, so an overrun faults
    // instead of corrupting a neighbour. Nothing is collected: Kernel.Free gives an object back. Slots are
    // zeroed when given back and frames come zeroed from PhysicalMemory, so every allocation is zero.
    // One lock covers the heap (#23: threads can be preempted); it is taken before the page-table and
    // frame-allocator locks.
    internal static unsafe class KernelHeap
    {
        public const ulong LargeThreshold = 2048;

        // The large-object window: 4 GiB below the map-stress scratch range, canonical in every format.
        private const ulong WindowBase = 0xFFFF_FFFE_0000_0000;
        private const ulong WindowSize = 4UL * 1024 * 1024 * 1024;
        private const ulong PageBytes = 4096;
        private const ulong WindowPages = WindowSize / PageBytes;

        // A large object's first page: magic, page count (guard not included), block size.
        private const ulong LargeMagic = 0x4C41_5247_444B_0001;    // "LARGDK", version 1
        private const ulong LargeHeaderBytes = 16;
        private const int UnmapBatch = 32;

        // Array size classes: powers of two from 16 to LargeThreshold.
        private const ulong SmallestClass = 16;

        private static SpinLock s_lock;
        private static SlabDirectory s_directory;
        private static PhysAddr s_directoryTable;
        private static ulong s_directoryFrames;
        private static FrameBitmap s_window;
        private static bool s_ready;

        public static ulong SlabPages { get; private set; }

        public static ulong LargePages { get; private set; }

        public static ulong DirectoryFrames => s_directoryFrames;

        public static bool Ready => s_ready;

        // After the kernel's own page tables are active: the window is mapped into them.
        public static void Initialise()
        {
            s_directoryFrames = 1;
            s_directoryTable = PhysicalMemory.AllocateContiguous(1, 1);
            s_directory = new SlabDirectory((SlabDirectory.Entry*)PhysicalMemory.Map(s_directoryTable), PageBytes / SlabDirectory.EntryBytes);

            var bitmapFrames = (FrameBitmap.WordsFor(WindowPages) * 8 + PageBytes - 1) / PageBytes;
            var bitmap = PhysicalMemory.AllocateContiguous(bitmapFrames, 1);
            s_window = new FrameBitmap(PhysicalMemory.Map(bitmap), WindowPages);
            s_window.MarkFree(0, WindowPages);
            s_ready = true;
        }

        public static void WriteReport()
        {
            KernelLog.Write("heap: ready, large-object window ");
            KernelLog.WriteSize(WindowSize);
            KernelLog.WriteLine();
        }

        // A zeroed block of `bytes` for an instance of a class: its own cache, or the large window.
        public static ulong AllocateForType(ulong typeKey, ulong bytes)
        {
            var state = SpinLock.Acquire(ref s_lock);
            var block = bytes <= LargeThreshold ? AllocateSlot(typeKey, RoundUp16(bytes)) : AllocateLarge(bytes);
            SpinLock.Release(ref s_lock, state);
            return block;
        }

        // A zeroed block of `bytes` for an array: a size-class cache, or the large window.
        public static ulong AllocateForArray(ulong bytes)
        {
            var state = SpinLock.Acquire(ref s_lock);
            ulong block;
            if (bytes > LargeThreshold)
            {
                block = AllocateLarge(bytes);
            }
            else
            {
                var size = SmallestClass;
                while (size < bytes)
                    size <<= 1;
                block = AllocateSlot(SlabDirectory.SizeClassKey((uint)size), size);
            }

            SpinLock.Release(ref s_lock, state);
            return block;
        }

        // Gives back the block that starts at `block` (the object's address minus its header).
        public static void Free(ulong block)
        {
            if (block >= WindowBase && block < WindowBase + WindowSize)
            {
                FreeLarge(block);
                return;
            }

            var state = SpinLock.Acquire(ref s_lock);
            FreeLocked(block);
            SpinLock.Release(ref s_lock, state);
        }

        private static void FreeLocked(ulong block)
        {
            var directMap = PhysicalMemory.DirectMapOffset;
            var page = block & ~(PageBytes - 1);
            // An emptied slab's page goes back to the frame allocator, so an object freed after its slab
            // emptied looks like one the heap never allocated; the message says both.
            if (block < directMap || block >= directMap + PhysicalMemory.FrameCount * PageBytes || !SlabPage.IsSlab(page))
                Panic.Now("freed an object the heap does not hold: never allocated, or freed already");

            var header = SlabPage.At(page);
            var wasFull = header->InUse == header->Capacity;
            switch (SlabPage.Give(page, block))
            {
                case SlabGiveResult.AlreadyFree:
                    Panic.Now("object freed twice");
                    break;
                case SlabGiveResult.NotASlot:
                    Panic.Now("freed an address that is not an object's start");
                    break;
            }

            var cache = s_directory.Find(header->Key);
            cache->Objects--;
            if (header->InUse == 0)
            {
                if (!wasFull)
                    Unlink(cache, page);
                header->Magic = 0;
                PhysicalMemory.Free(new PhysAddr(page - directMap));
                cache->Slabs--;
                SlabPages--;
            }
            else if (wasFull)
            {
                Link(cache, page);
            }
        }

        // For the heap-overrun scenario: where the guard page after a large object's pages starts.
        public static bool TryGetGuardPage(ulong block, out ulong guard)
        {
            guard = 0;
            var start = block - LargeHeaderBytes;
            if (block < WindowBase + LargeHeaderBytes || block >= WindowBase + WindowSize || (start & (PageBytes - 1)) != 0)
                return false;
            guard = start + *(ulong*)(start + 8) * PageBytes;
            return true;
        }

        private static ulong AllocateSlot(ulong key, ulong slotSize)
        {
            var cache = s_directory.Find(key);
            if (cache == null)
            {
                if (s_directory.NeedsGrowth)
                    GrowDirectory();
                cache = s_directory.Insert(key, (uint)slotSize);
            }

            var page = cache->PartialHead;
            if (page == 0)
            {
                var frame = PhysicalMemory.Allocate();
                page = PhysicalMemory.DirectMapOffset + frame.Value;
                SlabPage.Initialise(page, key, cache->SlotSize);
                Link(cache, page);
                cache->Slabs++;
                SlabPages++;
            }

            SlabPage.TryTake(page, out var slot);
            cache->Objects++;
            var header = SlabPage.At(page);
            if (header->InUse == header->Capacity)
                Unlink(cache, page);
            return slot;
        }

        private static ulong AllocateLarge(ulong bytes)
        {
            var pages = (LargeHeaderBytes + bytes + PageBytes - 1) / PageBytes;
            if (!s_window.TryAllocateContiguous(pages + 1, 1, out var first))
                Panic.Now("large-object window full");

            var start = WindowBase + first * PageBytes;
            for (ulong i = 0; i < pages; i++)
            {
                var result = KernelAddressSpace.Map(new VirtAddr(start + i * PageBytes), PhysicalMemory.Allocate(),
                    PageFlags.Read | PageFlags.Write);
                if (result != MapResult.Mapped)
                    Panic.Now("could not map a large object");
            }

            // The page after the last one stays unmapped: the guard.
            *(ulong*)start = LargeMagic;
            *(ulong*)(start + 8) = pages;
            LargePages += pages;
            return start + LargeHeaderBytes;
        }

        // Claimed under the lock, unmapped with no lock held (the TLB shootdown waits for other CPUs, #24), and
        // its addresses given back only after that, so nothing maps them again while a CPU still caches them.
        private static void FreeLarge(ulong block)
        {
            // Under a spinlock interrupts are masked, and a CPU waiting for that lock could never drop its TLB entries: the system would
            // hang, but only when two CPUs met there (#158). So this stops every time, on every machine.
            if (Cpus.Ready && !HalCpu.InterruptsEnabled)
                Panic.Now("freed a large object with interrupts masked");

            var start = block - LargeHeaderBytes;
            var index = (start - WindowBase) / PageBytes;
            var state = SpinLock.Acquire(ref s_lock);
            if ((start & (PageBytes - 1)) != 0 || s_window.IsFree(index) || *(ulong*)start != LargeMagic)
                Panic.Now("freed an object the heap did not allocate");

            var pages = *(ulong*)(start + 8);
            *(ulong*)start = 0;
            LargePages -= pages;
            SpinLock.Release(ref s_lock, state);

            var frames = stackalloc PhysAddr[UnmapBatch];
            for (ulong done = 0; done < pages;)
            {
                var batch = pages - done < UnmapBatch ? pages - done : UnmapBatch;
                KernelAddressSpace.Unmap(new VirtAddr(start + done * PageBytes), batch, frames);
                for (ulong i = 0; i < batch; i++)
                    PhysicalMemory.Free(frames[i]);
                done += batch;
            }

            state = SpinLock.Acquire(ref s_lock);
            for (ulong i = 0; i <= pages; i++)
                s_window.Free(index + i);
            SpinLock.Release(ref s_lock, state);
        }

        private static void GrowDirectory()
        {
            var frames = s_directoryFrames * 2;
            var table = PhysicalMemory.AllocateContiguous(frames, 1);
            s_directory.MoveTo((SlabDirectory.Entry*)PhysicalMemory.Map(table), frames * PageBytes / SlabDirectory.EntryBytes);
            for (ulong i = 0; i < s_directoryFrames; i++)
                PhysicalMemory.Free(PhysAddr.FromFrame(s_directoryTable.FrameNumber + i));
            s_directoryTable = table;
            s_directoryFrames = frames;
        }

        // The cache's partial list holds exactly its slabs with a free slot.
        private static void Link(SlabDirectory.Entry* cache, ulong page)
        {
            var header = SlabPage.At(page);
            header->Previous = 0;
            header->Next = cache->PartialHead;
            if (cache->PartialHead != 0)
                SlabPage.At(cache->PartialHead)->Previous = page;
            cache->PartialHead = page;
        }

        private static void Unlink(SlabDirectory.Entry* cache, ulong page)
        {
            var header = SlabPage.At(page);
            if (header->Previous != 0)
                SlabPage.At(header->Previous)->Next = header->Next;
            else
                cache->PartialHead = header->Next;
            if (header->Next != 0)
                SlabPage.At(header->Next)->Previous = header->Previous;
            header->Next = 0;
            header->Previous = 0;
        }


        private static ulong RoundUp16(ulong bytes) => (bytes + 15) & ~15UL;
    }
}
