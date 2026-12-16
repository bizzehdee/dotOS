using System.Runtime.InteropServices;

namespace DotKernel.Core.Mm
{
    // The kernel heap's caches, one per key: a class's MethodTable address for its per-type cache (plan
    // §21, "Kernel slabs"), or an odd number for an array size class, which no 8-aligned MethodTable can
    // equal. Open addressing with linear probing over a power-of-two table that the caller provides and
    // grows: when NeedsGrowth, it hands a table twice the size to MoveTo. Slabs name their cache by key,
    // never by entry address, so entries may move. Pure: compiled into the kernel and into tests/Host.
    internal unsafe struct SlabDirectory
    {
        public const int EntryBytes = 64;

        private Entry* _table;
        private ulong _capacity;

        public ulong Count { get; private set; }

        public ulong Capacity => _capacity;

        // Kept at most half full, so probes stay short and an empty slot always exists.
        public readonly bool NeedsGrowth => (Count + 1) * 2 > _capacity;

        // table: capacity zeroed entries, capacity a power of two.
        public SlabDirectory(Entry* table, ulong capacity)
        {
            _table = table;
            _capacity = capacity;
            Count = 0;
        }

        public static ulong SizeClassKey(uint slotSize) => ((ulong)slotSize << 1) | 1;

        public readonly Entry* Find(ulong key)
        {
            if (key == 0)
                return null;
            var mask = _capacity - 1;
            for (ulong probe = 0, index = Hash(key) & mask; probe < _capacity; probe++, index = (index + 1) & mask)
            {
                var entry = _table + index;
                if (entry->Key == key)
                    return entry;
                if (entry->Key == 0)
                    return null;
            }

            return null;
        }

        // A new, empty entry; null if the key is 0 or present, or the table needs to grow first.
        public Entry* Insert(ulong key, uint slotSize)
        {
            if (key == 0 || NeedsGrowth || Find(key) != null)
                return null;
            var entry = EmptySlot(_table, _capacity, key);
            entry->Key = key;
            entry->SlotSize = slotSize;
            Count++;
            return entry;
        }

        // Copies every entry into newTable (zeroed, a larger power of two) and switches to it. The old
        // table is the caller's to free.
        public void MoveTo(Entry* newTable, ulong newCapacity)
        {
            for (ulong i = 0; i < _capacity; i++)
            {
                var entry = _table + i;
                if (entry->Key != 0)
                    *EmptySlot(newTable, newCapacity, entry->Key) = *entry;
            }

            _table = newTable;
            _capacity = newCapacity;
        }

        private static Entry* EmptySlot(Entry* table, ulong capacity, ulong key)
        {
            var mask = capacity - 1;
            var index = Hash(key) & mask;
            while (table[index].Key != 0)
                index = (index + 1) & mask;
            return table + index;
        }

        // Fibonacci hashing of the key without its always-equal low bits.
        private static ulong Hash(ulong key) => (key >> 3) * 0x9E37_79B9_7F4A_7C15;

        // 64 bytes, so a 4 KiB frame holds 64 entries.
        [StructLayout(LayoutKind.Sequential, Size = EntryBytes)]
        internal struct Entry
        {
            public ulong Key;
            public ulong PartialHead;     // the first slab with a free slot, or 0
            public ulong Slabs;
            public ulong Objects;
            public uint SlotSize;
        }
    }
}
