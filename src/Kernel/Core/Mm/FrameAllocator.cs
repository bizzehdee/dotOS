using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;

namespace DotKernel.Core.Mm
{
    // The physical frame allocator (plan M2): a FrameBitmap covering frame 0 up to the highest usable or
    // bootloader-reclaimable frame, built from Limine's memory map and stored in the first usable entry
    // large enough to hold it, reached through the higher-half direct map. Usable frames start free;
    // bootloader-reclaimable ones stay in use until ReclaimBootloaderMemory, because they hold the page
    // tables and boot data the kernel still reads. Frame 0 is never handed out, so a zero PhysAddr can
    // mean "none". The memory map comes from firmware through the boot loader, so it is checked rather
    // than trusted: a usable or reclaimable entry that is not page-aligned, that wraps, or that overlaps
    // any other entry is skipped and counted. Pure: compiled into the kernel and into tests/Host.
    internal unsafe struct FrameAllocator
    {
        public const int MaxReclaimableRanges = 64;

        private FrameBitmap _bitmap;
        private fixed ulong _reclaimFirst[MaxReclaimableRanges];
        private fixed ulong _reclaimCount[MaxReclaimableRanges];
        private int _reclaimRanges;
        private bool _reclaimed;

        public ulong FreeFrames => _bitmap.FreeCount;

        public ulong FrameCount => _bitmap.FrameCount;

        // Usable frames handed to the bitmap, not counting the bitmap's own frames or frame 0.
        public ulong ManagedFrames { get; private set; }

        // Bootloader-reclaimable frames recorded for ReclaimBootloaderMemory; 0 once reclaimed.
        public ulong ReclaimablePendingFrames { get; private set; }

        // Reclaimable ranges beyond MaxReclaimableRanges: they stay in use.
        public ulong ReclaimableRangesDropped { get; private set; }

        // Usable or reclaimable entries the checks refused.
        public ulong EntriesSkipped { get; private set; }

        public PhysAddr BitmapAddress { get; private set; }

        public ulong BitmapBytes { get; private set; }

        public static bool TryInitialise(MemoryMapResponse* map, ulong directMapOffset, out FrameAllocator allocator, out FrameAllocatorFailure failure)
        {
            allocator = default;
            failure = FrameAllocatorFailure.None;
            if (map == null || map->Entries == null || map->EntryCount == 0)
            {
                failure = FrameAllocatorFailure.NoMemoryMap;
                return false;
            }

            // Pass 1: the extent the bitmap must cover, and how many entries the checks refuse.
            ulong frameCount = 0;
            ulong skipped = 0;
            var anyUsable = false;
            for (ulong i = 0; i < map->EntryCount; i++)
            {
                var entry = map->Entries[i];
                if (entry == null || !IsManagedType(entry->Type))
                    continue;
                if (!IsAcceptable(map, i))
                {
                    skipped++;
                    continue;
                }

                var end = (entry->Base + entry->Length) >> PhysAddr.FrameShift;
                if (end > frameCount)
                    frameCount = end;
                anyUsable |= entry->Type == MemoryMapEntryType.Usable;
            }

            if (!anyUsable)
            {
                failure = FrameAllocatorFailure.NoUsableMemory;
                return false;
            }

            // Pass 2: the first usable entry that can hold the bitmap.
            var bitmapBytes = FrameBitmap.WordsFor(frameCount) * sizeof(ulong);
            var bitmapFrames = (bitmapBytes + PhysAddr.FrameSize - 1) / PhysAddr.FrameSize;
            ulong bitmapBase = 0;
            var placed = false;
            for (ulong i = 0; i < map->EntryCount && !placed; i++)
            {
                var entry = map->Entries[i];
                if (entry == null || entry->Type != MemoryMapEntryType.Usable || !IsAcceptable(map, i))
                    continue;
                if (entry->Length / PhysAddr.FrameSize >= bitmapFrames)
                {
                    bitmapBase = entry->Base;
                    placed = true;
                }
            }

            if (!placed)
            {
                failure = FrameAllocatorFailure.NoRoomForBitmap;
                return false;
            }

            allocator._bitmap = new FrameBitmap((ulong*)(directMapOffset + bitmapBase), frameCount);
            allocator.BitmapAddress = new PhysAddr(bitmapBase);
            allocator.BitmapBytes = bitmapBytes;
            allocator.EntriesSkipped = skipped;

            // Pass 3: free the usable entries, then take back the bitmap's frames and frame 0, and
            // record the reclaimable ones.
            for (ulong i = 0; i < map->EntryCount; i++)
            {
                var entry = map->Entries[i];
                if (entry == null || !IsManagedType(entry->Type) || !IsAcceptable(map, i))
                    continue;

                var first = entry->Base >> PhysAddr.FrameShift;
                var count = entry->Length >> PhysAddr.FrameShift;
                if (entry->Type == MemoryMapEntryType.Usable)
                {
                    allocator._bitmap.MarkFree(first, count);
                }
                else if (allocator._reclaimRanges < MaxReclaimableRanges)
                {
                    allocator._reclaimFirst[allocator._reclaimRanges] = first;
                    allocator._reclaimCount[allocator._reclaimRanges] = count;
                    allocator._reclaimRanges++;
                    allocator.ReclaimablePendingFrames += count;
                }
                else
                {
                    allocator.ReclaimableRangesDropped++;
                }
            }

            allocator._bitmap.MarkUsed(bitmapBase >> PhysAddr.FrameShift, bitmapFrames);
            allocator._bitmap.MarkUsed(0, 1);
            allocator.ManagedFrames = allocator._bitmap.FreeCount;
            return true;
        }

        public bool TryAllocate(out PhysAddr address)
        {
            var found = _bitmap.TryAllocate(out var frame);
            address = found ? PhysAddr.FromFrame(frame) : default;
            return found;
        }

        // count frames in a row, the first a multiple of alignmentFrames (a power of two).
        public bool TryAllocateContiguous(ulong count, ulong alignmentFrames, out PhysAddr address)
        {
            var found = _bitmap.TryAllocateContiguous(count, alignmentFrames, out var frame);
            address = found ? PhysAddr.FromFrame(frame) : default;
            return found;
        }

        public FrameFreeResult Free(PhysAddr address)
        {
            if (address.Value % PhysAddr.FrameSize != 0 || address.FrameNumber == 0)
                return FrameFreeResult.OutOfRange;
            return _bitmap.Free(address.FrameNumber);
        }

        public bool IsFree(PhysAddr address) => _bitmap.IsFree(address.FrameNumber);

        // Frees the recorded bootloader-reclaimable ranges. Only once the kernel no longer uses
        // anything Limine left there: its page tables, its responses and the device tree.
        public void ReclaimBootloaderMemory()
        {
            if (_reclaimed)
                return;
            _reclaimed = true;
            for (var i = 0; i < _reclaimRanges; i++)
            {
                _bitmap.MarkFree(_reclaimFirst[i], _reclaimCount[i]);
                ManagedFrames += _reclaimCount[i];
            }

            if (_bitmap.IsFree(0))
            {
                _bitmap.MarkUsed(0, 1);
                ManagedFrames--;
            }

            ReclaimablePendingFrames = 0;
        }

        private static bool IsManagedType(MemoryMapEntryType type) =>
            type == MemoryMapEntryType.Usable || type == MemoryMapEntryType.BootloaderReclaimable;

        // A usable or reclaimable entry the allocator may hand out: page-aligned, non-empty, not wrapping,
        // and overlapping no other entry of any type.
        private static bool IsAcceptable(MemoryMapResponse* map, ulong index)
        {
            var entry = map->Entries[index];
            if (entry->Length == 0 || entry->Base % PhysAddr.FrameSize != 0 || entry->Length % PhysAddr.FrameSize != 0)
                return false;
            if (entry->Length > ~0UL - entry->Base)
                return false;

            var end = entry->Base + entry->Length;
            for (ulong j = 0; j < map->EntryCount; j++)
            {
                var other = map->Entries[j];
                if (j == index || other == null || other->Length == 0)
                    continue;
                var otherEnd = other->Length > ~0UL - other->Base ? ~0UL : other->Base + other->Length;
                if (other->Base < end && entry->Base < otherEnd)
                    return false;
            }

            return true;
        }
    }
}
