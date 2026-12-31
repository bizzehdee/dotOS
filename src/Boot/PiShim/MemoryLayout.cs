using DotKernel.Hal.Limine;

namespace DotOS.Boot.PiShim
{
    /// <summary>
    /// What is where in physical memory, as the memory map that the kernel gets has it: whole pages, in order, none twice, neighbours
    /// of the same kind as one. Pure: compiled into tests/Host.
    /// </summary>
    internal unsafe struct MemoryLayout
    {
        public const int MaxEntries = 64;
        private const ulong PageBytes = 4096;

        private fixed ulong _bases[MaxEntries];
        private fixed ulong _ends[MaxEntries];
        private fixed ulong _types[MaxEntries];

        public int Count { get; private set; }

        /// <summary>There was more to say than there are entries: the map is not to be used.</summary>
        public bool IsFull { get; private set; }

        public MemoryMapEntry this[int index] => new()
        {
            Base = _bases[index],
            Length = _ends[index] - _bases[index],
            Type = (MemoryMapEntryType)_types[index],
        };

        /// <summary>Memory that is there, before anything in it is set aside. A page that is only partly there is left out.</summary>
        public void AddUsable(ulong address, ulong bytes)
        {
            if (bytes > ulong.MaxValue - address)
                bytes = ulong.MaxValue - address;
            var start = (address + PageBytes - 1) & ~(PageBytes - 1);
            var end = (address + bytes) & ~(PageBytes - 1);
            if (start >= address && start < end)
                Set(start, end, MemoryMapEntryType.Usable);
        }

        /// <summary>These bytes, with the whole of the pages that they are in, are of this kind from now on, whatever they were.</summary>
        public void Take(ulong address, ulong bytes, MemoryMapEntryType type)
        {
            if (bytes == 0 || bytes > ulong.MaxValue - PageBytes - address)
                return;
            Set(address & ~(PageBytes - 1), (address + bytes + PageBytes - 1) & ~(PageBytes - 1), type);
        }

        /// <summary>Takes whole pages of usable memory, from as high up as there are any.</summary>
        public bool TryAllocate(ulong bytes, ulong alignment, MemoryMapEntryType type, out ulong address)
        {
            address = 0;
            bytes = (bytes + PageBytes - 1) & ~(PageBytes - 1);
            if (alignment < PageBytes)
                alignment = PageBytes;
            for (var i = Count - 1; i >= 0; i--)
            {
                if (_types[i] != (ulong)MemoryMapEntryType.Usable || _ends[i] - _bases[i] < bytes)
                    continue;
                var start = (_ends[i] - bytes) & ~(alignment - 1);
                // 0 would say that there is none.
                if (start < _bases[i] || start == 0)
                    continue;
                address = start;
                Set(start, start + bytes, type);
                return !IsFull;
            }

            return false;
        }

        private void Set(ulong start, ulong end, MemoryMapEntryType type)
        {
            // Out of the entries that are there.
            for (var i = 0; i < Count; i++)
            {
                if (_ends[i] <= start || _bases[i] >= end)
                    continue;
                if (_bases[i] < start && _ends[i] > end)
                {
                    var rest = _ends[i];
                    _ends[i] = start;
                    Insert(i + 1, end, rest, _types[i]);
                    break;
                }

                if (_bases[i] < start)
                    _ends[i] = start;
                else if (_ends[i] > end)
                    _bases[i] = end;
                else
                    Remove(i--);
            }

            var at = 0;
            while (at < Count && _bases[at] < start)
                at++;
            Insert(at, start, end, (ulong)type);
            if (IsFull)
                return;
            if (at + 1 < Count && _bases[at + 1] == _ends[at] && _types[at + 1] == _types[at])
            {
                _ends[at] = _ends[at + 1];
                Remove(at + 1);
            }

            if (at > 0 && _ends[at - 1] == _bases[at] && _types[at - 1] == _types[at])
            {
                _ends[at - 1] = _ends[at];
                Remove(at);
            }
        }

        private void Insert(int at, ulong start, ulong end, ulong type)
        {
            if (Count == MaxEntries)
            {
                IsFull = true;
                return;
            }

            for (var i = Count; i > at; i--)
            {
                _bases[i] = _bases[i - 1];
                _ends[i] = _ends[i - 1];
                _types[i] = _types[i - 1];
            }

            _bases[at] = start;
            _ends[at] = end;
            _types[at] = type;
            Count++;
        }

        private void Remove(int at)
        {
            Count--;
            for (var i = at; i < Count; i++)
            {
                _bases[i] = _bases[i + 1];
                _ends[i] = _ends[i + 1];
                _types[i] = _types[i + 1];
            }
        }
    }
}
