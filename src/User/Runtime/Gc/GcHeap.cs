namespace DotOS.User.Runtime.Gc
{
    /// <summary>
    /// One run of heap memory (#43): a small-object segment of one size class, or one large object. Descriptors live in
    /// pages of their own and never move.
    /// </summary>
    internal unsafe struct Segment
    {
        public ulong Base;
        public ulong End;

        /// <summary>The first block; the mark bitmap fills the bytes from <see cref="Base"/> to here.</summary>
        public ulong BlocksStart;

        public ulong BlockBytes;
        public uint BlockCount;
        public uint FreeCount;

        /// <summary>The size class, or -1 for a large object.</summary>
        public int SizeClass;

        /// <summary>The first free block: its header word links the next, its MethodTable word is 0.</summary>
        public ulong FreeHead;

        public Segment* NextWithFree;
        public bool InFreeList;
        public bool LargeMarked;

        /// <summary>Links spare descriptors, and segments waiting to be released.</summary>
        public Segment* NextSpare;
    }

    /// <summary>
    /// The mark-sweep heap (#43, plan §2 M8): non-moving, with size-class free lists. Small objects (up to
    /// <see cref="SizeClasses.MaxSmall"/> bytes, header included) come from 256 KiB segments of one size class each, whose
    /// first bytes are the mark bitmap; larger objects get pages of their own. Memory comes from a page source, which
    /// gives zeroed, page-aligned runs and takes them back. The caller serialises every call (one lock), stops every
    /// thread that could touch the heap between <see cref="BeginCollection"/> and <see cref="Sweep"/>, and hands back
    /// memory with <see cref="ReleasePending"/> only after they run again: no page-source call is made while they are
    /// stopped, since a stopped thread may hold the page source's own lock. Pure: compiled into the user runtime and into
    /// tests/Host.
    /// </summary>
    internal unsafe struct GcHeap
    {
        public const ulong PageBytes = 4096;
        public const ulong SegmentPages = 64;
        public const ulong SegmentBytes = SegmentPages * PageBytes;

        /// <summary>The fewest bytes allocated between two collections.</summary>
        public const ulong MinimumTrigger = 4UL * 1024 * 1024;

        private const int MarkStackPages = 16;

        private delegate*<ulong, ulong> _allocatePages;
        private delegate*<ulong, void> _freePages;

        private Segment** _index;
        private int _count;
        private int _capacity;
        private ulong _indexPages;

        private Segment* _spare;
        private Segment* _released;
        private fixed ulong _freeByClass[SizeClasses.Count];

        private ulong* _stack;
        private int _stackCount;
        private int _stackCapacity;
        private ulong _stackPages;
        private bool _overflowed;
        private bool _grewStackNeeded;

        /// <summary>Bytes of segments and large objects the heap holds.</summary>
        public ulong CommittedBytes;

        /// <summary>Bytes of live blocks after the last collection, with those that were kept for threads.</summary>
        public ulong LiveBytes;

        public ulong AllocatedSinceCollection;
        public ulong Collections;

        /// <summary>Whether the mark stack overflowed in the last collection (and the rescan path ran).</summary>
        public bool Overflowed;

        public void Initialise(delegate*<ulong, ulong> allocatePages, delegate*<ulong, void> freePages)
        {
            _allocatePages = allocatePages;
            _freePages = freePages;
        }

        /// <summary>Whether enough has been allocated since the last collection that the heap should collect.</summary>
        public bool ShouldCollect => AllocatedSinceCollection >= (LiveBytes > MinimumTrigger ? LiveBytes : MinimumTrigger);

        /// <summary>How many segments and large objects there are.</summary>
        public int SegmentCount => _count;

        /// <summary>A zeroed block of at least <paramref name="bytes"/> (header included), or 0 when the page source refuses.</summary>
        public ulong Allocate(ulong bytes)
        {
            var sizeClass = SizeClasses.For(bytes);
            if (sizeClass < 0)
                return AllocateLarge(bytes);

            var block = TakeBlock(sizeClass);
            if (block != 0)
                Zero((byte*)block, SizeClasses.BlockBytes(sizeClass));
            return block;
        }

        /// <summary>
        /// Up to <paramref name="count"/> blocks of a class for one thread (#230), linked by their header words and not zeroed; 0 when the page source
        /// refuses. They stay free blocks to everyone who looks.
        /// </summary>
        public ulong TakeBlocks(int sizeClass, int count)
        {
            var first = TakeBlock(sizeClass);
            if (first == 0)
                return 0;
            var last = first;
            // The rest only while there are free ones: none of it is worth a segment.
            for (var i = 1; i < count && _freeByClass[sizeClass] != 0; i++)
            {
                var block = TakeBlock(sizeClass);
                *(ulong*)last = block;
                last = block;
            }

            *(ulong*)last = 0;
            return first;
        }

        /// <summary>Takes back a block of <see cref="TakeBlocks"/> that nothing was made of.</summary>
        public void Return(ulong block)
        {
            var segment = SegmentFor(block);
            *(ulong*)block = segment->FreeHead;
            segment->FreeHead = block;
            segment->FreeCount++;
            if (segment->InFreeList)
                return;
            segment->NextWithFree = (Segment*)_freeByClass[segment->SizeClass];
            segment->InFreeList = true;
            _freeByClass[segment->SizeClass] = (ulong)segment;
        }

        /// <summary>
        /// During a collection: the sweep leaves this small block as it is, though it may have no type yet, and nothing in it is looked at, as nothing was
        /// stored there yet.
        /// </summary>
        public void Keep(ulong block)
        {
            var segment = SegmentFor(block);
            var index = (block - segment->BlocksStart) / segment->BlockBytes;
            ((byte*)segment->Base)[index >> 3] |= (byte)(1 << (int)(index & 7));
        }

        private ulong TakeBlock(int sizeClass)
        {
            var segment = (Segment*)_freeByClass[sizeClass];
            if (segment == null)
            {
                segment = NewSegment(sizeClass);
                if (segment == null)
                    return 0;
            }

            var block = segment->FreeHead;
            segment->FreeHead = *(ulong*)block;
            if (--segment->FreeCount == 0)
            {
                _freeByClass[sizeClass] = (ulong)segment->NextWithFree;
                segment->NextWithFree = null;
                segment->InFreeList = false;
            }

            AllocatedSinceCollection += segment->BlockBytes;
            return block;
        }

        /// <summary>
        /// The object (its MethodTable pointer's address) whose block holds <paramref name="address"/>, interior addresses
        /// included; false for a free block or an address outside the heap.
        /// </summary>
        public bool FindObject(ulong address, out ulong obj)
        {
            obj = 0;
            var segment = SegmentFor(address);
            if (segment == null)
                return false;
            ulong block;
            if (segment->SizeClass < 0)
            {
                block = segment->Base;
            }
            else
            {
                if (address < segment->BlocksStart)
                    return false;
                var index = (address - segment->BlocksStart) / segment->BlockBytes;
                if (index >= segment->BlockCount)
                    return false;
                block = segment->BlocksStart + index * segment->BlockBytes;
            }

            if (*(ulong*)(block + GcDesc.HeaderBytes) == 0)
                return false;
            obj = block + GcDesc.HeaderBytes;
            return true;
        }

        /// <summary>
        /// Readies a collection: a mark stack, grown if the last one overflowed. Call before stopping the other threads:
        /// it may take pages. Without memory the old stack (or none) serves, and overflow rescans make up for it.
        /// </summary>
        public void BeginCollection()
        {
            if (_stack == null || _grewStackNeeded)
            {
                var pages = _stack == null ? (ulong)MarkStackPages : _stackPages * 2;
                var fresh = _allocatePages(pages);
                if (fresh != 0)
                {
                    if (_stack != null)
                        _freePages((ulong)_stack);
                    _stack = (ulong*)fresh;
                    _stackPages = pages;
                    _stackCapacity = (int)(pages * PageBytes / sizeof(ulong));
                }
            }

            _grewStackNeeded = false;
            _stackCount = 0;
            _overflowed = false;
            Overflowed = false;
        }

        /// <summary>Marks the object holding <paramref name="value"/>, if any, and queues it for scanning. For roots, conservative or not.</summary>
        public void Mark(ulong value)
        {
            if (!FindObject(value, out var obj))
                return;
            var segment = SegmentFor(obj);
            if (segment->SizeClass < 0)
            {
                if (segment->LargeMarked)
                    return;
                segment->LargeMarked = true;
            }
            else
            {
                var index = (obj - GcDesc.HeaderBytes - segment->BlocksStart) / segment->BlockBytes;
                var bits = (byte*)segment->Base;
                var bit = (byte)(1 << (int)(index & 7));
                if ((bits[index >> 3] & bit) != 0)
                    return;
                bits[index >> 3] |= bit;
            }

            if (_stackCount < _stackCapacity)
                _stack[_stackCount++] = obj;
            else
                _overflowed = true;
        }

        /// <summary>Marks every object the object at <paramref name="obj"/> refers to: for roots outside the heap (statics, frozen objects).</summary>
        public void MarkFieldsOf(ulong obj)
        {
            fixed (GcHeap* self = &this)
            {
                var visitor = new MarkVisitor { Heap = self };
                GcDesc.Scan((byte*)obj, ref visitor);
            }
        }

        /// <summary>Marks everything reachable from what has been marked so far.</summary>
        public void Drain()
        {
            while (true)
            {
                while (_stackCount > 0)
                    MarkFieldsOf(_stack[--_stackCount]);
                if (!_overflowed)
                    return;

                // Some marked objects were never queued: scan every marked object again until none is missed.
                _overflowed = false;
                Overflowed = true;
                _grewStackNeeded = true;
                for (var i = 0; i < _count; i++)
                    RescanMarked(_index[i]);
            }
        }

        /// <summary>
        /// Frees every unmarked object and clears the marks. Empty segments beyond one per size class, and unmarked large
        /// objects, leave the heap and wait for <see cref="ReleasePending"/>.
        /// </summary>
        public void Sweep()
        {
            for (var c = 0; c < SizeClasses.Count; c++)
                _freeByClass[c] = 0;
            ulong keptEmpty = 0;
            LiveBytes = 0;
            var kept = 0;
            for (var i = 0; i < _count; i++)
            {
                var segment = _index[i];
                var release = segment->SizeClass < 0 ? SweepLarge(segment) : SweepSmall(segment, ref keptEmpty);
                if (release)
                {
                    CommittedBytes -= segment->End - segment->Base;
                    segment->NextSpare = _released;
                    _released = segment;
                    continue;
                }

                _index[kept++] = segment;
                if (segment->SizeClass >= 0 && segment->FreeCount > 0)
                {
                    segment->NextWithFree = (Segment*)_freeByClass[segment->SizeClass];
                    segment->InFreeList = true;
                    _freeByClass[segment->SizeClass] = (ulong)segment;
                }
            }

            _count = kept;
            AllocatedSinceCollection = 0;
            Collections++;
        }

        /// <summary>Gives the page source back the memory <see cref="Sweep"/> released. Call once the other threads run again.</summary>
        public void ReleasePending()
        {
            while (_released != null)
            {
                var segment = _released;
                _released = segment->NextSpare;
                _freePages(segment->Base);
                segment->NextSpare = _spare;
                _spare = segment;
            }
        }

        private bool SweepSmall(Segment* segment, ref ulong keptEmpty)
        {
            var bits = (byte*)segment->Base;
            ulong next = 0;
            uint free = 0;
            uint live = 0;
            for (var i = (long)segment->BlockCount - 1; i >= 0; i--)
            {
                var block = segment->BlocksStart + (ulong)i * segment->BlockBytes;
                var typeWord = (ulong*)(block + GcDesc.HeaderBytes);
                // Without a type it is a thread's own block, kept for it (#230).
                if ((bits[i >> 3] & (1 << (int)(i & 7))) != 0)
                {
                    live++;
                    continue;
                }

                *typeWord = 0;
                *(ulong*)block = next;
                next = block;
                free++;
            }

            Zero(bits, segment->BlocksStart - segment->Base);
            segment->FreeHead = next;
            segment->FreeCount = free;
            segment->NextWithFree = null;
            segment->InFreeList = false;
            LiveBytes += live * segment->BlockBytes;
            if (live != 0)
                return false;

            // Keep one empty segment per size class, so a class that empties and refills does not churn pages.
            var classBit = 1UL << segment->SizeClass;
            if ((keptEmpty & classBit) == 0)
            {
                keptEmpty |= classBit;
                return false;
            }

            return true;
        }

        private bool SweepLarge(Segment* segment)
        {
            if (!segment->LargeMarked)
                return true;
            segment->LargeMarked = false;
            LiveBytes += segment->BlockBytes;
            return false;
        }

        private void RescanMarked(Segment* segment)
        {
            if (segment->SizeClass < 0)
            {
                if (segment->LargeMarked)
                    MarkFieldsOf(segment->Base + GcDesc.HeaderBytes);
                return;
            }

            var bits = (byte*)segment->Base;
            for (uint i = 0; i < segment->BlockCount; i++)
            {
                var obj = segment->BlocksStart + i * segment->BlockBytes + GcDesc.HeaderBytes;
                if ((bits[i >> 3] & (1 << (int)(i & 7))) == 0 || *(ulong*)obj == 0)
                    continue;
                MarkFieldsOf(obj);
                while (_stackCount > 0)
                    MarkFieldsOf(_stack[--_stackCount]);
            }
        }

        private ulong AllocateLarge(ulong bytes)
        {
            var pages = (bytes + PageBytes - 1) / PageBytes;
            if (!EnsureIndexRoom())
                return 0;
            var segment = TakeDescriptor();
            if (segment == null)
                return 0;
            var memory = _allocatePages(pages);
            if (memory == 0)
            {
                GiveDescriptor(segment);
                return 0;
            }

            segment->Base = memory;
            segment->End = memory + pages * PageBytes;
            segment->BlocksStart = memory;
            segment->BlockBytes = pages * PageBytes;
            segment->BlockCount = 1;
            segment->FreeCount = 0;
            segment->SizeClass = -1;
            segment->FreeHead = 0;
            segment->LargeMarked = false;
            Insert(segment);
            CommittedBytes += pages * PageBytes;
            AllocatedSinceCollection += pages * PageBytes;
            return memory;
        }

        private Segment* NewSegment(int sizeClass)
        {
            if (!EnsureIndexRoom())
                return null;
            var segment = TakeDescriptor();
            if (segment == null)
                return null;
            var memory = _allocatePages(SegmentPages);
            if (memory == 0)
            {
                GiveDescriptor(segment);
                return null;
            }

            var blockBytes = SizeClasses.BlockBytes(sizeClass);
            var blocks = SegmentBytes / blockBytes;
            var bitmapBytes = ((blocks + 7) / 8 + 15) & ~15UL;
            blocks = (SegmentBytes - bitmapBytes) / blockBytes;

            segment->Base = memory;
            segment->End = memory + SegmentBytes;
            segment->BlocksStart = memory + bitmapBytes;
            segment->BlockBytes = blockBytes;
            segment->BlockCount = (uint)blocks;
            segment->SizeClass = sizeClass;
            segment->LargeMarked = false;

            // Fresh pages are zero: every MethodTable word reads free. Link the blocks in address order.
            ulong next = 0;
            for (var i = (long)blocks - 1; i >= 0; i--)
            {
                var block = segment->BlocksStart + (ulong)i * blockBytes;
                *(ulong*)block = next;
                next = block;
            }

            segment->FreeHead = next;
            segment->FreeCount = (uint)blocks;
            segment->NextWithFree = (Segment*)_freeByClass[sizeClass];
            segment->InFreeList = true;
            _freeByClass[sizeClass] = (ulong)segment;
            Insert(segment);
            CommittedBytes += SegmentBytes;
            return segment;
        }

        // The segment whose memory holds `address`: a binary search over the index, sorted by base.
        private Segment* SegmentFor(ulong address)
        {
            int low = 0, high = _count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (_index[middle]->Base <= address)
                    low = middle + 1;
                else
                    high = middle;
            }

            if (low == 0)
                return null;
            var segment = _index[low - 1];
            return address < segment->End ? segment : null;
        }

        private void Insert(Segment* segment)
        {
            var at = _count;
            while (at > 0 && _index[at - 1]->Base > segment->Base)
            {
                _index[at] = _index[at - 1];
                at--;
            }

            _index[at] = segment;
            _count++;
        }

        private bool EnsureIndexRoom()
        {
            if (_count < _capacity)
                return true;
            var pages = _indexPages == 0 ? 1 : _indexPages * 2;
            var fresh = (Segment**)_allocatePages(pages);
            if (fresh == null)
                return false;
            for (var i = 0; i < _count; i++)
                fresh[i] = _index[i];
            if (_index != null)
                _freePages((ulong)_index);
            _index = fresh;
            _indexPages = pages;
            _capacity = (int)(pages * PageBytes / (ulong)sizeof(Segment*));
            return true;
        }

        private Segment* TakeDescriptor()
        {
            if (_spare == null)
            {
                var page = (Segment*)_allocatePages(1);
                if (page == null)
                    return null;
                var count = (int)(PageBytes / (ulong)sizeof(Segment));
                for (var i = 0; i < count; i++)
                {
                    page[i].NextSpare = _spare;
                    _spare = &page[i];
                }
            }

            var segment = _spare;
            _spare = segment->NextSpare;
            segment->NextSpare = null;
            segment->NextWithFree = null;
            segment->InFreeList = false;
            return segment;
        }

        private void GiveDescriptor(Segment* segment)
        {
            segment->NextSpare = _spare;
            _spare = segment;
        }

        internal static void Zero(byte* start, ulong bytes)
        {
            var words = (ulong*)start;
            for (ulong i = 0; i < bytes / 8; i++)
                words[i] = 0;
        }

        private struct MarkVisitor : IReferenceVisitor
        {
            public GcHeap* Heap;

            public void Visit(ulong* slot) => Heap->Mark(*slot);
        }
    }
}
