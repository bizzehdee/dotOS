namespace DotKernel.User.Runtime
{
    /// <summary>
    /// The free address ranges of the page heap's window (#42): released ranges, sorted and coalesced, taken first fit;
    /// then a frontier that moves up through the never-used rest of the window, and back down when the range just below
    /// it is released. The list lives in memory the caller provides and grows (<see cref="MoveStorage"/>); a range can be
    /// released without a new entry only while <see cref="IsFull"/> is false, so the caller grows the list first. Pure:
    /// compiled into the user runtime and into tests/Host.
    /// </summary>
    internal unsafe struct AddressRanges
    {
        public const ulong PageBytes = 4096;

        private PageRange* _free;
        private int _count;
        private int _capacity;
        private ulong _frontier;
        private ulong _limit;

        public void Initialise(ulong low, ulong high, PageRange* storage, int capacity)
        {
            _frontier = low;
            _limit = high;
            _free = storage;
            _count = 0;
            _capacity = capacity;
        }

        public int Count => _count;

        public bool IsFull => _count >= _capacity;

        /// <summary>The lowest address never taken (or given back down to).</summary>
        public ulong Frontier => _frontier;

        public PageRange At(int index) => _free[index];

        /// <summary>Moves the list to <paramref name="storage"/>, which must hold at least <see cref="Count"/> entries.</summary>
        public void MoveStorage(PageRange* storage, int capacity)
        {
            for (var i = 0; i < _count; i++)
                storage[i] = _free[i];
            _free = storage;
            _capacity = capacity;
        }

        /// <summary>The address of <paramref name="pages"/> free pages, now taken; 0 when the window has no room.</summary>
        public ulong Take(ulong pages)
        {
            if (pages == 0)
                return 0;
            for (var i = 0; i < _count; i++)
            {
                if (_free[i].Pages < pages)
                    continue;
                var address = _free[i].Address;
                if (_free[i].Pages == pages)
                    RemoveAt(i);
                else
                {
                    _free[i].Address += pages * PageBytes;
                    _free[i].Pages -= pages;
                }

                return address;
            }

            if (pages > (_limit - _frontier) / PageBytes)
                return 0;
            var taken = _frontier;
            _frontier += pages * PageBytes;
            return taken;
        }

        /// <summary>
        /// Gives back <paramref name="pages"/> pages at <paramref name="address"/>, which <see cref="Take"/> returned.
        /// False, and nothing changes, when the range needs an entry of its own and the list is full.
        /// </summary>
        public bool Give(ulong address, ulong pages)
        {
            var end = address + pages * PageBytes;
            if (end == _frontier)
            {
                _frontier = address;
                if (_count > 0 && _free[_count - 1].Address + _free[_count - 1].Pages * PageBytes == _frontier)
                {
                    _frontier = _free[_count - 1].Address;
                    _count--;
                }

                return true;
            }

            var index = 0;
            while (index < _count && _free[index].Address < address)
                index++;

            var joinsBelow = index > 0 && _free[index - 1].Address + _free[index - 1].Pages * PageBytes == address;
            var joinsAbove = index < _count && _free[index].Address == end;
            if (joinsBelow && joinsAbove)
            {
                _free[index - 1].Pages += pages + _free[index].Pages;
                RemoveAt(index);
                return true;
            }

            if (joinsBelow)
            {
                _free[index - 1].Pages += pages;
                return true;
            }

            if (joinsAbove)
            {
                _free[index].Address = address;
                _free[index].Pages += pages;
                return true;
            }

            if (IsFull)
                return false;
            for (var i = _count; i > index; i--)
                _free[i] = _free[i - 1];
            _free[index].Address = address;
            _free[index].Pages = pages;
            _count++;
            return true;
        }

        private void RemoveAt(int index)
        {
            for (var i = index; i < _count - 1; i++)
                _free[i] = _free[i + 1];
            _count--;
        }
    }

    /// <summary>A run of pages: its first address and how many.</summary>
    internal struct PageRange
    {
        public ulong Address;
        public ulong Pages;
    }
}
