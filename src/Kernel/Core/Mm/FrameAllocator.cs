using System;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;

namespace DotKernel.Core.Mm
{
    // The physical frame allocator (plan M2): a FrameBitmap covering frame 0 up to the highest usable or
    // bootloader-reclaimable frame, built from Limine's memory map and stored in the first usable entry
    // large enough to hold it, reached through the higher-half direct map. Usable frames start free;
    // bootloader-reclaimable ones stay in use until ReclaimBootloaderMemory, because they hold the page
    // tables and boot data the kernel still reads. Frame 0 is never handed out, so a zero PhysAddr can
    // mean "none". Beside the bitmap, an owner table records each frame's one owner (plan P4): Reserved
    // for what is not managed RAM, Free, or who holds it; a free must name the owner, so a frame that was
    // never RAM, or that someone else holds, is refused. The bitmap and the table always agree: a frame's
    // bit is clear exactly when its owner is Free. The memory map comes from firmware through the boot loader, so it is checked rather
    // than trusted: a usable or reclaimable entry that is not page-aligned, that wraps, or that overlaps
    // any other entry is skipped and counted. With several NUMA nodes (#103) it takes one that is preferred: what that has
    // not comes from the nearest that has, and at last from anywhere. Pure: compiled into the kernel and into tests/Host.
    internal unsafe struct FrameAllocator
    {
        public const int MaxReclaimableRanges = 64;

        // More than any gap seen so far, and little to go without.
        private const ulong MaxFirmwareGapBytes = 64 * 1024;

        private FrameBitmap _bitmap;
        private uint* _owners;
        private fixed ulong _reclaimFirst[MaxReclaimableRanges];
        private fixed ulong _reclaimCount[MaxReclaimableRanges];
        private int _reclaimRanges;
        private bool _reclaimed;
        private MemoryNodes _nodes;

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

        public ulong OwnerTableBytes { get; private set; }

        public int ReclaimableRanges => _reclaimRanges;

        /// <summary>From now on a frame can come from a preferred one of <paramref name="nodes"/>, which are finished.</summary>
        public void SetNodes(in MemoryNodes nodes)
        {
            _nodes = nodes;
            CountNodes();
        }

        public ulong FreeOn(int node) => _nodes.FreeOn(node);

        public ulong ManagedOn(int node) => _nodes.ManagedOn(node);

        public int ChooseHome(ReadOnlySpan<int> homes, ReadOnlySpan<int> cpus) => HomeChoice.Choose(ref _nodes, homes, cpus);

        public int NodeOf(PhysAddr address) => _nodes.NodeOf(address.FrameNumber);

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
                if (entry == null || !IsManagedType(entry->Type) || IsFirmwareGap(map, i))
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

            // Pass 2: the first usable entry that can hold the bitmap and, right after it, the owner table.
            var bitmapBytes = FrameBitmap.WordsFor(frameCount) * sizeof(ulong);
            var ownerBytes = frameCount * sizeof(uint);
            var bitmapFrames = (bitmapBytes + ownerBytes + PhysAddr.FrameSize - 1) / PhysAddr.FrameSize;
            ulong bitmapBase = 0;
            var placed = false;
            for (ulong i = 0; i < map->EntryCount && !placed; i++)
            {
                var entry = map->Entries[i];
                if (entry == null || entry->Type != MemoryMapEntryType.Usable || !IsAcceptable(map, i) || IsFirmwareGap(map, i))
                    continue;

                // Never at frame 0, which stays reserved whatever the map says.
                var start = entry->Base == 0 ? PhysAddr.FrameSize : entry->Base;
                var length = entry->Length - (start - entry->Base);
                if (length / PhysAddr.FrameSize >= bitmapFrames)
                {
                    bitmapBase = start;
                    placed = true;
                }
            }

            if (!placed)
            {
                failure = FrameAllocatorFailure.NoRoomForBitmap;
                return false;
            }

            allocator._bitmap = new FrameBitmap((ulong*)(directMapOffset + bitmapBase), frameCount);
            allocator._owners = (uint*)(directMapOffset + bitmapBase + bitmapBytes);
            for (ulong frame = 0; frame < frameCount; frame++)
                allocator._owners[frame] = FrameOwner.Reserved.Value;
            allocator.BitmapAddress = new PhysAddr(bitmapBase);
            allocator.BitmapBytes = bitmapBytes;
            allocator.OwnerTableBytes = ownerBytes;
            allocator.EntriesSkipped = skipped;

            // Pass 3: free the usable entries, then take back the bitmap's frames and frame 0, and
            // record the reclaimable ones.
            for (ulong i = 0; i < map->EntryCount; i++)
            {
                var entry = map->Entries[i];
                if (entry == null || !IsManagedType(entry->Type) || !IsAcceptable(map, i) || IsFirmwareGap(map, i))
                    continue;

                var first = entry->Base >> PhysAddr.FrameShift;
                var count = entry->Length >> PhysAddr.FrameShift;
                if (entry->Type == MemoryMapEntryType.Usable)
                {
                    allocator._bitmap.MarkFree(first, count);
                    allocator.SetOwner(first, count, FrameOwner.Free);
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
            allocator.SetOwner(bitmapBase >> PhysAddr.FrameShift, bitmapFrames, FrameOwner.Kernel);
            allocator._bitmap.MarkUsed(0, 1);
            allocator.SetOwner(0, 1, FrameOwner.Reserved);
            allocator.ManagedFrames = allocator._bitmap.FreeCount;
            return true;
        }

        public bool TryAllocate(FrameOwner owner, out PhysAddr address) => TryAllocate(owner, MemoryNodes.None, out address);

        /// <summary>A frame for <paramref name="owner"/>, on <paramref name="node"/> if that has one, else on the nearest that has.</summary>
        public bool TryAllocate(FrameOwner owner, int node, out PhysAddr address)
        {
            var found = TryAllocateNear(node, 1, 1, out var frame);
            if (!found)
            {
                found = _bitmap.TryAllocate(out frame);
                if (found)
                    _nodes.Took(_nodes.NodeOf(frame), 1);
            }

            address = found ? PhysAddr.FromFrame(frame) : default;
            if (found)
                _owners[frame] = owner.Value;
            return found;
        }

        // count frames in a row, the first a multiple of alignmentFrames (a power of two).
        public bool TryAllocateContiguous(ulong count, ulong alignmentFrames, FrameOwner owner, out PhysAddr address) =>
            TryAllocateContiguous(count, alignmentFrames, owner, MemoryNodes.None, out address);

        /// <summary>As the other overload, all of it on <paramref name="node"/> or the nearest that has such a run.</summary>
        public bool TryAllocateContiguous(ulong count, ulong alignmentFrames, FrameOwner owner, int node, out PhysAddr address)
        {
            var found = TryAllocateNear(node, count, alignmentFrames, out var frame);
            if (!found)
            {
                found = _bitmap.TryAllocateContiguous(count, alignmentFrames, out frame);
                if (found)
                    TookEach(frame, count);
            }

            address = found ? PhysAddr.FromFrame(frame) : default;
            if (found)
                SetOwner(frame, count, owner);
            return found;
        }

        // As above, all below `limit` (#101: where an x86 CPU starts). By looking at each: it happens once, at boot.
        public bool TryAllocateBelow(PhysAddr limit, ulong count, FrameOwner owner, out PhysAddr address)
        {
            for (ulong first = 1; first + count <= limit.FrameNumber && first + count <= _bitmap.FrameCount; first++)
            {
                ulong free = 0;
                while (free < count && _bitmap.IsFree(first + free))
                    free++;
                if (free < count)
                    continue;
                _bitmap.MarkUsed(first, count);
                TookEach(first, count);
                SetOwner(first, count, owner);
                address = PhysAddr.FromFrame(first);
                return true;
            }

            address = default;
            return false;
        }

        // What freeing `address` on behalf of `owner` would do, without doing it.
        public FrameFreeResult CheckFree(PhysAddr address, FrameOwner owner)
        {
            if (address.Value % PhysAddr.FrameSize != 0 || address.FrameNumber >= _bitmap.FrameCount)
                return FrameFreeResult.OutOfRange;
            var current = FrameOwner.FromValue(_owners[address.FrameNumber]);
            if (current.Kind == FrameOwnerKind.Reserved)
                return FrameFreeResult.NotManaged;
            if (current.Kind == FrameOwnerKind.Free)
                return FrameFreeResult.AlreadyFree;
            return current.Is(owner) ? FrameFreeResult.Freed : FrameFreeResult.NotOwner;
        }

        // Frees `address` if `owner` holds it; otherwise changes nothing and says why.
        public FrameFreeResult Free(PhysAddr address, FrameOwner owner)
        {
            var result = CheckFree(address, owner);
            if (result != FrameFreeResult.Freed)
                return result;
            _bitmap.Free(address.FrameNumber);
            _nodes.GotBack(address.FrameNumber);
            _owners[address.FrameNumber] = FrameOwner.Free.Value;
            return FrameFreeResult.Freed;
        }

        /// <summary>
        /// Hands a frame from <paramref name="from"/> to <paramref name="to"/> without freeing it (a memory object moved
        /// between processes, #37); false, changing nothing, unless <paramref name="from"/> holds it now.
        /// </summary>
        public bool Reassign(PhysAddr address, FrameOwner from, FrameOwner to)
        {
            if (CheckFree(address, from) != FrameFreeResult.Freed || to.Kind is FrameOwnerKind.Free or FrameOwnerKind.Reserved)
                return false;
            _owners[address.FrameNumber] = to.Value;
            return true;
        }

        public bool IsFree(PhysAddr address) => _bitmap.IsFree(address.FrameNumber);

        public FrameOwner OwnerOf(PhysAddr address) =>
            address.FrameNumber < _bitmap.FrameCount ? FrameOwner.FromValue(_owners[address.FrameNumber]) : FrameOwner.Reserved;

        /// <summary>Whether it is memory that a process holds: no device's registers, and nothing of the firmware's or the kernel's.</summary>
        public bool IsProcessMemory(PhysAddr address) => OwnerOf(address).Kind == FrameOwnerKind.Process;

        // The index-th range ReclaimBootloaderMemory will free, for zeroing it first.
        public void GetReclaimableRange(int index, out PhysAddr first, out ulong frames)
        {
            first = PhysAddr.FromFrame(_reclaimFirst[index]);
            frames = _reclaimCount[index];
        }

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
                SetOwner(_reclaimFirst[i], _reclaimCount[i], FrameOwner.Free);
                ManagedFrames += _reclaimCount[i];
            }

            if (_bitmap.IsFree(0))
            {
                _bitmap.MarkUsed(0, 1);
                SetOwner(0, 1, FrameOwner.Reserved);
                ManagedFrames--;
            }

            ReclaimablePendingFrames = 0;
            CountNodes();
        }

        // `count` frames in a row on `node`, or on the nearest node that has them; false when none has, or without a preference.
        private bool TryAllocateNear(int node, ulong count, ulong alignment, out ulong frame)
        {
            frame = 0;
            for (var place = 0; node != MemoryNodes.None && place < _nodes.NodeCount; place++)
            {
                var from = _nodes.Nearest(node, place);
                if (_nodes.FreeOn(from) < count)
                    continue;
                for (var range = 0; range < _nodes.RangeCount; range++)
                {
                    if (_nodes.NodeOfRange(range) != from || !TryAllocateIn(range, count, alignment, out frame))
                        continue;
                    _nodes.Took(from, count);
                    return true;
                }
            }

            return false;
        }

        private bool TryAllocateIn(int range, ulong count, ulong alignment, out ulong frame)
        {
            var hint = _nodes.HintOf(range);
            var end = _nodes.EndOf(range);
            if (count != 1 || alignment != 1)
                return _bitmap.TryAllocateContiguous(count, alignment, hint, end, out frame);
            var found = _bitmap.TryAllocateIn(hint, end, out frame);
            _nodes.SetHint(range, found ? frame + 1 : end);
            return found;
        }

        private void TookEach(ulong first, ulong count)
        {
            for (var frame = first; _nodes.RangeCount != 0 && frame < first + count; frame++)
                _nodes.Took(_nodes.NodeOf(frame), 1);
        }

        // By looking at each frame: twice, at boot.
        private void CountNodes()
        {
            for (var node = 0; node < _nodes.NodeCount; node++)
            {
                ulong free = 0;
                ulong managed = 0;
                for (var range = 0; range < _nodes.RangeCount; range++)
                {
                    if (_nodes.NodeOfRange(range) != node)
                        continue;
                    _nodes.SetHint(range, _nodes.FirstOf(range));
                    for (var frame = _nodes.FirstOf(range); frame < _nodes.EndOf(range) && frame < _bitmap.FrameCount; frame++)
                    {
                        var kind = FrameOwner.FromValue(_owners[frame]).Kind;
                        free += kind == FrameOwnerKind.Free ? 1UL : 0;
                        managed += kind == FrameOwnerKind.Reserved ? 0 : 1UL;
                    }
                }

                _nodes.SetCounts(node, free, managed);
            }
        }

        private void SetOwner(ulong first, ulong count, FrameOwner owner)
        {
            for (var frame = first; frame < first + count && frame < _bitmap.FrameCount; frame++)
                _owners[frame] = owner.Value;
        }

        /// <summary>
        /// Whether a usable entry is a small gap in the firmware's own ACPI NVS memory (#260). OVMF reads from one as the machine wakes, before it has written there, and
        /// crashes over what it finds. So nobody gets these frames, and whoever starts the allocator zeroes them.
        /// </summary>
        public static bool IsFirmwareGap(MemoryMapResponse* map, ulong index)
        {
            var gap = map->Entries[index];
            if (gap == null || gap->Type != MemoryMapEntryType.Usable || gap->Length > MaxFirmwareGapBytes || !IsAcceptable(map, index))
                return false;
            var isBelow = false;
            var isAbove = false;
            for (ulong i = 0; i < map->EntryCount; i++)
            {
                var other = map->Entries[i];
                if (other == null || other->Type != MemoryMapEntryType.AcpiNvs || other->Length == 0)
                    continue;
                isBelow |= other->Base + other->Length == gap->Base;
                isAbove |= other->Base == gap->Base + gap->Length;
            }

            return isBelow && isAbove;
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
