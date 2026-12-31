namespace DotKernel.Core.Mm
{
    // One bit per 4 KiB physical frame, 1 meaning in use (plan §21, "Frame allocator"). The words live
    // wherever the caller put them; the bitmap only reads and writes them. A next-free hint, the lowest
    // word that may hold a free frame, keeps single allocations from rescanning used memory. Bits past
    // the last frame stay set, so they are never handed out. Pure: compiled into the kernel and into
    // tests/Host.
    internal unsafe struct FrameBitmap
    {
        private const int BitsPerWord = 64;
        private const ulong AllUsed = ~0UL;

        private readonly ulong* _words;
        private readonly ulong _wordCount;
        private ulong _hint;

        // Every frame starts in use; the caller frees what is usable.
        public FrameBitmap(ulong* words, ulong frameCount)
        {
            _words = words;
            FrameCount = frameCount;
            _wordCount = (frameCount + BitsPerWord - 1) / BitsPerWord;
            _hint = 0;
            FreeCount = 0;
            for (ulong i = 0; i < _wordCount; i++)
                _words[i] = AllUsed;
        }

        public ulong FrameCount { get; }

        public ulong FreeCount { get; private set; }

        public static ulong WordsFor(ulong frameCount) => (frameCount + BitsPerWord - 1) / BitsPerWord;

        public bool IsFree(ulong frame) => frame < FrameCount && (_words[frame / BitsPerWord] & Bit(frame)) == 0;

        // Marks [first, first + count) in use, clipped to the bitmap.
        public void MarkUsed(ulong first, ulong count)
        {
            var end = ClippedEnd(first, count);
            for (var frame = first; frame < end; frame++)
            {
                ref var word = ref _words[frame / BitsPerWord];
                if ((word & Bit(frame)) == 0)
                {
                    word |= Bit(frame);
                    FreeCount--;
                }
            }
        }

        // Marks [first, first + count) free, clipped to the bitmap.
        public void MarkFree(ulong first, ulong count)
        {
            var end = ClippedEnd(first, count);
            for (var frame = first; frame < end; frame++)
            {
                ref var word = ref _words[frame / BitsPerWord];
                if ((word & Bit(frame)) != 0)
                {
                    word &= ~Bit(frame);
                    FreeCount++;
                }
            }

            if (first < end && first / BitsPerWord < _hint)
                _hint = first / BitsPerWord;
        }

        // The lowest free frame at or after the hint.
        public bool TryAllocate(out ulong frame)
        {
            for (var index = _hint; index < _wordCount; index++)
            {
                var word = _words[index];
                if (word == AllUsed)
                    continue;

                var bit = LowestClearBit(word);
                _words[index] = word | (1UL << bit);
                FreeCount--;
                _hint = index;
                frame = index * BitsPerWord + (ulong)bit;
                return true;
            }

            _hint = _wordCount;
            frame = 0;
            return false;
        }

        /// <summary>The lowest free frame from <paramref name="from"/> to before <paramref name="end"/> (#103: one node's memory).</summary>
        public bool TryAllocateIn(ulong from, ulong end, out ulong frame)
        {
            if (end > FrameCount)
                end = FrameCount;
            for (var index = from / BitsPerWord; index * BitsPerWord < end; index++)
            {
                var word = _words[index];
                if (index == from / BitsPerWord)
                    word |= Bit(from) - 1;
                if (word == AllUsed)
                    continue;

                frame = index * BitsPerWord + (ulong)LowestClearBit(word);
                if (frame >= end)
                    break;
                _words[index] |= Bit(frame);
                FreeCount--;
                return true;
            }

            frame = 0;
            return false;
        }

        // The lowest run of count free frames whose first frame is a multiple of alignment (a power of
        // two). Each frame is examined about once: after a used frame the search restarts at the next
        // aligned frame past it.
        public bool TryAllocateContiguous(ulong count, ulong alignment, out ulong first) =>
            TryAllocateContiguous(count, alignment, _hint * BitsPerWord, FrameCount, out first);

        /// <summary>As the other overload, but all of it from <paramref name="from"/> to before <paramref name="end"/> (#103).</summary>
        public bool TryAllocateContiguous(ulong count, ulong alignment, ulong from, ulong end, out ulong first)
        {
            first = 0;
            if (end > FrameCount)
                end = FrameCount;
            if (count == 0 || alignment == 0 || (alignment & (alignment - 1)) != 0 || count > end)
                return false;

            var start = AlignUp(from, alignment);
            while (start <= end - count)
            {
                var used = FirstUsed(start, count);
                if (used == FrameCount)
                {
                    MarkUsed(start, count);
                    first = start;
                    return true;
                }

                var next = AlignUp(used + 1, alignment);
                if (next <= used)
                    return false;   // overflow
                start = next;
            }

            return false;
        }

        public FrameFreeResult Free(ulong frame)
        {
            if (frame >= FrameCount)
                return FrameFreeResult.OutOfRange;
            ref var word = ref _words[frame / BitsPerWord];
            if ((word & Bit(frame)) == 0)
                return FrameFreeResult.AlreadyFree;

            word &= ~Bit(frame);
            FreeCount++;
            if (frame / BitsPerWord < _hint)
                _hint = frame / BitsPerWord;
            return FrameFreeResult.Freed;
        }

        // The first used frame in [start, start + count), or FrameCount if all are free.
        private ulong FirstUsed(ulong start, ulong count)
        {
            for (var frame = start; frame < start + count; frame++)
            {
                if ((_words[frame / BitsPerWord] & Bit(frame)) != 0)
                    return frame;
            }

            return FrameCount;
        }

        private ulong ClippedEnd(ulong first, ulong count)
        {
            if (first >= FrameCount)
                return first;
            return count > FrameCount - first ? FrameCount : first + count;
        }

        private static ulong AlignUp(ulong value, ulong alignment)
        {
            var aligned = (value + alignment - 1) & ~(alignment - 1);
            return aligned < value ? ~0UL : aligned;
        }

        private static ulong Bit(ulong frame) => 1UL << (int)(frame % BitsPerWord);

        // word has at least one clear bit.
        private static int LowestClearBit(ulong word)
        {
            var bit = 0;
            while ((word & 1) != 0)
            {
                word >>= 1;
                bit++;
            }

            return bit;
        }
    }
}
