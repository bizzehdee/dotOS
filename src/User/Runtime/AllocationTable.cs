namespace DotKernel.User.Runtime
{
    /// <summary>
    /// The page heap's live allocations (#42), sorted by mapped address, so <see cref="Find"/> can binary-search them:
    /// where each is mapped, how many pages, the unmapped guard pages reserved below it, and its memory object's handle.
    /// Lives in memory the caller provides and grows (<see cref="MoveStorage"/>). Pure: compiled into the user runtime and
    /// into tests/Host.
    /// </summary>
    internal unsafe struct AllocationTable
    {
        private PageAllocation* _entries;
        private int _count;
        private int _capacity;

        public void Initialise(PageAllocation* storage, int capacity)
        {
            _entries = storage;
            _count = 0;
            _capacity = capacity;
        }

        public int Count => _count;

        public bool IsFull => _count >= _capacity;

        public PageAllocation At(int index) => _entries[index];

        public void MoveStorage(PageAllocation* storage, int capacity)
        {
            for (var i = 0; i < _count; i++)
                storage[i] = _entries[i];
            _entries = storage;
            _capacity = capacity;
        }

        /// <summary>Records <paramref name="allocation"/>; false when full.</summary>
        public bool Add(PageAllocation allocation)
        {
            if (IsFull)
                return false;
            var index = LowerBound(allocation.Address);
            for (var i = _count; i > index; i--)
                _entries[i] = _entries[i - 1];
            _entries[index] = allocation;
            _count++;
            return true;
        }

        /// <summary>The index of the allocation mapped at exactly <paramref name="address"/>, or -1.</summary>
        public int Find(ulong address)
        {
            var index = LowerBound(address);
            return index < _count && _entries[index].Address == address ? index : -1;
        }

        /// <summary>The index of the allocation whose mapped pages hold <paramref name="address"/>, or -1.</summary>
        public int FindContaining(ulong address)
        {
            var index = LowerBound(address + 1) - 1;
            if (index < 0)
                return -1;
            var entry = _entries[index];
            return address - entry.Address < entry.Pages * AddressRanges.PageBytes ? index : -1;
        }

        public PageAllocation RemoveAt(int index)
        {
            var removed = _entries[index];
            for (var i = index; i < _count - 1; i++)
                _entries[i] = _entries[i + 1];
            _count--;
            return removed;
        }

        // The first index whose address is at or above `address`.
        private int LowerBound(ulong address)
        {
            int low = 0, high = _count;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (_entries[middle].Address < address)
                    low = middle + 1;
                else
                    high = middle;
            }

            return low;
        }
    }

    /// <summary>One page-heap allocation: where it is mapped, its size, the guard pages below it and its memory object.</summary>
    internal struct PageAllocation
    {
        public ulong Address;
        public ulong Pages;
        public ulong GuardPages;
        public ulong Handle;
    }
}
