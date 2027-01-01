#nullable disable
using DotOS.Abi;
using SpinLock = DotKernel.Core.Sync.SpinLock;

namespace DotKernel.Core.Caps
{
    /// <summary>
    /// A process's capabilities (#33): slots that grow by doubling up to a limit (the capability quota, #38), handed out
    /// from a free list. A handle is <c>generation &lt;&lt; 24 | index</c>; index 0 is never a slot, so 0 is never valid,
    /// and a slot's generation changes every time it is freed, so a handle that outlived its capability is refused rather
    /// than reaching whatever later occupies the slot. Lookups copy what the caller needs and take a reference on the
    /// object under the table's lock, so a concurrent close cannot free it under the caller. Pure: compiled into the
    /// kernel and into tests/Host.
    /// </summary>
    internal sealed class CapabilityTable
    {
        public const int IndexBits = 24;
        public const uint MaxSlots = (1u << IndexBits) - 1;
        private const ulong IndexMask = (1UL << IndexBits) - 1;
        private const uint NoFree = 0;

        private SpinLock _lock;
        private Capability[] _slots;
        private ulong[] _generations;
        private uint[] _nextFree;
        private uint _freeHead;
        private uint _used;
        private uint _peak;
        private Outgrown _outgrown;

        [KernelAllocates]
        public CapabilityTable(uint initialSlots, uint limit)
        {
            Limit = limit < MaxSlots ? limit : MaxSlots;
            var size = initialSlots < 2 ? 2 : initialSlots;
            _slots = new Capability[size];
            _generations = new ulong[size];
            _nextFree = new uint[size];
            LinkFree(1, (uint)size);
        }

        /// <summary>The most capabilities it may hold.</summary>
        public uint Limit { get; private set; }

        /// <summary>The most capabilities it held at once (#215).</summary>
        public uint Peak => _peak;

        public uint Count
        {
            get
            {
                var state = SpinLock.Acquire(ref _lock);
                var used = _used;
                SpinLock.Release(ref _lock, state);
                return used;
            }
        }

        /// <summary>Changes the limit (the capability quota, #38); never below what is in use.</summary>
        public bool TrySetLimit(uint limit)
        {
            var state = SpinLock.Acquire(ref _lock);
            var ok = limit >= _used && limit <= MaxSlots;
            if (ok)
                Limit = limit;
            SpinLock.Release(ref _lock, state);
            return ok;
        }

        /// <summary>Puts <paramref name="capability"/> in a free slot; <see cref="Status.QuotaExceeded"/> at the limit.</summary>
        [KernelAllocates]
        public Status Insert(Capability capability, out ulong handle)
        {
            handle = 0;
            var state = SpinLock.Acquire(ref _lock);
            if (_used >= Limit)
            {
                SpinLock.Release(ref _lock, state);
                return Status.QuotaExceeded;
            }

            _used++;
            handle = Place(capability);
            SpinLock.Release(ref _lock, state);
            return Status.Ok;
        }

        /// <summary>
        /// Counts a slot as used, for <see cref="InsertReserved"/>, so that a move takes nothing from its sender before it is sure of its place (#254).
        /// <paramref name="isWithin"/> for a move within this table, which frees as many slots as it takes.
        /// </summary>
        public bool TryReserve(bool isWithin)
        {
            var state = SpinLock.Acquire(ref _lock);
            var ok = _used < Limit || isWithin;
            if (ok)
                _used++;
            SpinLock.Release(ref _lock, state);
            return ok;
        }

        /// <summary>Puts <paramref name="capability"/> in the slot that was reserved; gives its handle.</summary>
        [KernelAllocates]
        public ulong InsertReserved(Capability capability)
        {
            var state = SpinLock.Acquire(ref _lock);
            var handle = Place(capability);
            SpinLock.Release(ref _lock, state);
            return handle;
        }

        /// <summary>
        /// The capability <paramref name="handle"/> names, if it is of <paramref name="type"/> (or any, with
        /// <see cref="ObjectType.None"/>) and carries every right in <paramref name="rights"/>. On success the object has
        /// gained a reference, which the caller gives back with <see cref="KernelObject.Release"/>.
        /// </summary>
        public Status Lookup(ulong handle, ObjectType type, Rights rights, out KernelObject target, out Rights held, out ulong badge)
        {
            target = null;
            held = Rights.None;
            badge = 0;
            var state = SpinLock.Acquire(ref _lock);
            var status = Find(handle, out var capability);
            if (status == Status.Ok && type != ObjectType.None && capability.Object.Type != type)
                status = Status.WrongType;
            if (status == Status.Ok && (capability.Rights & rights) != rights)
                status = Status.MissingRights;
            if (status == Status.Ok)
            {
                target = capability.Object;
                held = capability.Rights;
                badge = capability.Badge;
                target.AddReference();
            }

            SpinLock.Release(ref _lock, state);
            return status;
        }

        /// <summary>The capability itself, for derivation-tree work under the derivation tree's lock (#34).</summary>
        public Status Find(ulong handle, out Capability capability, bool alreadyLocked)
        {
            if (alreadyLocked)
                return Find(handle, out capability);
            var state = SpinLock.Acquire(ref _lock);
            var status = Find(handle, out capability);
            SpinLock.Release(ref _lock, state);
            return status;
        }

        /// <summary>Empties <paramref name="capability"/>'s slot and moves the slot to its next generation.</summary>
        public void Remove(Capability capability)
        {
            var state = SpinLock.Acquire(ref _lock);
            var index = capability.Index;
            if (capability.Table == this && index != 0 && index < _slots.Length && _slots[index] == capability)
            {
                _slots[index] = null;
                _generations[index]++;
                _nextFree[index] = _freeHead;
                _freeHead = index;
                _used--;
                capability.Table = null;
                capability.Index = 0;
            }

            SpinLock.Release(ref _lock, state);
        }

        /// <summary>Every capability it holds, for a process's death (#40), in slot order; null entries are free slots.</summary>
        public Capability At(uint index)
        {
            var state = SpinLock.Acquire(ref _lock);
            var capability = index < _slots.Length ? _slots[index] : null;
            SpinLock.Release(ref _lock, state);
            return capability;
        }

        public uint Capacity => (uint)_slots.Length;

        /// <summary>Whether growth left arrays to free; for tests.</summary>
        public bool HasOutgrown => _outgrown != null;

        /// <summary>
        /// Frees the arrays that growth replaced (#158). Called with no lock held: large ones are unmapped, which waits for the other
        /// CPUs, and one that waits for a lock held here could not answer.
        /// </summary>
        public void FreeOutgrown()
        {
            if (_outgrown == null)
                return;                     // or just not seen yet, and then the next close does it
            var state = SpinLock.Acquire(ref _lock);
            var outgrown = _outgrown;
            _outgrown = null;
            SpinLock.Release(ref _lock, state);
            while (outgrown != null)
            {
                var next = outgrown.Next;
                Kernel.Free(outgrown.Slots);
                Kernel.Free(outgrown.Generations);
                Kernel.Free(outgrown.NextFree);
                Kernel.Free(outgrown);
                outgrown = next;
            }
        }

        /// <summary>Frees the table and its arrays, once it holds no capability (its process is gone).</summary>
        public void Free()
        {
            FreeOutgrown();
            Kernel.Free(_slots);
            Kernel.Free(_generations);
            Kernel.Free(_nextFree);
            Kernel.Free(this);
        }

        // Into a slot that is counted already, under the lock.
        [KernelAllocates]
        private ulong Place(Capability capability)
        {
            if (_freeHead == NoFree)
                Grow();
            var index = _freeHead;
            _freeHead = _nextFree[index];
            _slots[index] = capability;
            if (_used > _peak)
                _peak = _used;
            capability.Table = this;
            capability.Index = index;
            return (_generations[index] << IndexBits) | index;
        }

        private Status Find(ulong handle, out Capability capability)
        {
            capability = null;
            var index = handle & IndexMask;
            if (index == 0 || index >= (ulong)_slots.Length)
                return Status.InvalidHandle;
            var slot = _slots[index];
            if (slot == null || _generations[index] != handle >> IndexBits)
                return Status.InvalidHandle;
            capability = slot;
            return Status.Ok;
        }

        [KernelAllocates]
        private void Grow()
        {
            var size = (uint)_slots.Length;
            var grown = size * 2 > MaxSlots ? MaxSlots : size * 2;
            var slots = new Capability[grown];
            var generations = new ulong[grown];
            var nextFree = new uint[grown];
            for (var i = 0; i < size; i++)
            {
                slots[i] = _slots[i];
                generations[i] = _generations[i];
                nextFree[i] = _nextFree[i];
            }

            // Not freed here, under this table's lock, the derivation tree's and perhaps an endpoint's: the next close does it. As sizes
            // double, all that waits is smaller than what is in use.
            _outgrown = new Outgrown { Slots = _slots, Generations = _generations, NextFree = _nextFree, Next = _outgrown };
            _slots = slots;
            _generations = generations;
            _nextFree = nextFree;
            LinkFree(size, grown);
        }

        // Slots [from, to) onto the free list, lowest first out.
        private void LinkFree(uint from, uint to)
        {
            for (var i = to; i > from; i--)
            {
                _nextFree[i - 1] = _freeHead;
                _freeHead = i - 1;
            }
        }

        private sealed class Outgrown
        {
            public Capability[] Slots;
            public ulong[] Generations;
            public uint[] NextFree;
            public Outgrown Next;
        }
    }
}
