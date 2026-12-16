using DotKernel.Core.Debug;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Mm
{
    // The kernel heap (plan M2, §21): every `new` in the kernel ends here, through Core/Rt/Allocation.cs.
    // Blocks up to 2 KiB come from slab caches: one cache per class, keyed by its MethodTable, so freed
    // memory is only reused for the same type, and one per size class for arrays. Bigger blocks get pages
    // of their own in a virtual window, each followed by an unmapped guard page, so an overrun faults
    // instead of corrupting a neighbour. Nothing is collected: Kernel.Free gives an object back. Slots and
    // pages are zero when handed out. One CPU runs until M5, which adds a lock.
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

        // Array size classes: powers of two from 16 to LargeThreshold.
        private const ulong SmallestClass = 16;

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
            ZeroFrames(s_directoryTable, 1);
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
        public static ulong AllocateForType(ulong typeKey, ulong bytes) =>
            bytes <= LargeThreshold ? AllocateSlot(typeKey, RoundUp16(bytes)) : AllocateLarge(bytes);

        // A zeroed block of `bytes` for an array: a size-class cache, or the large window.
        public static ulong AllocateForArray(ulong bytes)
        {
            if (bytes > LargeThreshold)
                return AllocateLarge(bytes);
            var size = SmallestClass;
            while (size < bytes)
                size <<= 1;
            return AllocateSlot(SlabDirectory.SizeClassKey((uint)size), size);
        }

        // Gives back the block that starts at `block` (the object's address minus its header).
        public static void Free(ulong block)
        {
            if (block >= WindowBase && block < WindowBase + WindowSize)
            {
                FreeLarge(block);
                return;
            }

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
                ZeroFrames(frame, 1);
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
                var frame = PhysicalMemory.Allocate();
                ZeroFrames(frame, 1);
                var result = HalMmu.Map(KernelAddressSpace.Root, new VirtAddr(start + i * PageBytes), frame,
                    PageFlags.Read | PageFlags.Write, PageSize.Size4K);
                if (result != MapResult.Mapped)
                    Panic.Now("could not map a large object");
            }

            // The page after the last one stays unmapped: the guard.
            *(ulong*)start = LargeMagic;
            *(ulong*)(start + 8) = pages;
            LargePages += pages;
            return start + LargeHeaderBytes;
        }

        private static void FreeLarge(ulong block)
        {
            var start = block - LargeHeaderBytes;
            var index = (start - WindowBase) / PageBytes;
            if ((start & (PageBytes - 1)) != 0 || s_window.IsFree(index) || *(ulong*)start != LargeMagic)
                Panic.Now("freed an object the heap did not allocate");

            var pages = *(ulong*)(start + 8);
            *(ulong*)start = 0;
            for (ulong i = 0; i < pages; i++)
            {
                var address = new VirtAddr(start + i * PageBytes);
                HalMmu.Translate(KernelAddressSpace.Root, address, out var frame, out _, out _);
                HalMmu.Unmap(KernelAddressSpace.Root, address, PageSize.Size4K);
                HalMmu.InvalidateLocal(address);
                ZeroFrames(frame, 1);
                PhysicalMemory.Free(frame);
            }

            for (ulong i = 0; i <= pages; i++)
                s_window.Free(index + i);
            LargePages -= pages;
        }

        private static void GrowDirectory()
        {
            var frames = s_directoryFrames * 2;
            var table = PhysicalMemory.AllocateContiguous(frames, 1);
            ZeroFrames(table, frames);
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

        private static void ZeroFrames(PhysAddr first, ulong frames)
        {
            var words = PhysicalMemory.Map(first);
            for (ulong i = 0; i < frames * PageBytes / 8; i++)
                words[i] = 0;
        }

        private static ulong RoundUp16(ulong bytes) => (bytes + 15) & ~15UL;
    }
}
