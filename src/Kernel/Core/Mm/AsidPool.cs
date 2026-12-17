namespace DotKernel.Core.Mm
{
    /// <summary>
    /// The address-space identifiers user roots are tagged with (#29). ASID 0 is never handed out: it is what the
    /// kernel's own root and every address space that found the pool empty share, and a switch into such a space
    /// flushes it. An ASID comes back only once its TLB entries are gone from every CPU, so no stale entry can be
    /// read through it by its next owner. Not thread-safe: <c>AddressSpace</c> holds its lock. Pure: compiled into
    /// the kernel and into tests/Host.
    /// </summary>
    internal sealed class AsidPool
    {
        /// <summary>The shared ASID: none of its own.</summary>
        public const int Shared = 0;

        private readonly ulong[] _used;
        private readonly int _count;
        private int _next = 1;

        /// <summary>A pool of <paramref name="count"/> ASIDs, 0 included; 1 or less means the CPU has none.</summary>
        [KernelAllocates]
        public AsidPool(int count)
        {
            _count = count < 1 ? 1 : count;
            _used = new ulong[(_count + 63) / 64];
            _used[0] = 1;   // ASID 0
        }

        /// <summary>How many ASIDs are handed out now.</summary>
        public int InUse { get; private set; }

        /// <summary>An unused ASID, or <see cref="Shared"/> when every one is taken or the CPU has none.</summary>
        public int Allocate()
        {
            for (var tried = 1; tried < _count; tried++)
            {
                var asid = _next;
                _next = _next + 1 >= _count ? 1 : _next + 1;
                var bit = 1UL << (asid % 64);
                if ((_used[asid / 64] & bit) != 0)
                    continue;
                _used[asid / 64] |= bit;
                InUse++;
                return asid;
            }

            return Shared;
        }

        /// <summary>
        /// Takes back <paramref name="asid"/>, which the caller has already invalidated on every CPU. Returns false,
        /// changing nothing, for <see cref="Shared"/>, an ASID out of range or one not handed out.
        /// </summary>
        public bool Release(int asid)
        {
            if (asid <= Shared || asid >= _count)
                return false;
            var bit = 1UL << (asid % 64);
            if ((_used[asid / 64] & bit) == 0)
                return false;
            _used[asid / 64] &= ~bit;
            InUse--;
            return true;
        }
    }
}
