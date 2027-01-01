#nullable disable
using DotOS.Abi;
using DotKernel.Core.Sched;
using DotKernel.Core.Sync;
using SpinLock = DotKernel.Core.Sync.SpinLock;

namespace DotKernel.Core.Caps
{
    /// <summary>
    /// A process's quota (#38, D18): memory in bytes and threads, each a limit and an amount used; its capability table's
    /// limit; and its scheduling group's weight.
    /// <para>
    /// Memory (#257): the limit is a ceiling for which nothing is set aside. What is set aside is the guarantee, for the
    /// process's own use. It commits the larger of its guarantee and its use, and what its children commit, and that never
    /// passes its limit or any ancestor's: a tree never holds more than its root was given.
    /// </para>
    /// <para>
    /// Threads, capabilities and weight are carved from the creator's, whose limits drop by exactly what it gives (decided
    /// 2026-12-17). When the process dies the unused part goes back up to its nearest live ancestor, and so does every later
    /// refund, for objects that outlived it.
    /// </para>
    /// Reference counted: every charge holds a reference, so a dead quota lives until its last charge is refunded. One
    /// lock for all quotas: charges are not on any hot path. Pure: compiled into the kernel and into tests/Host.
    /// </summary>
    internal sealed class Quota
    {
        private const uint MinimumWeight = 1;

        private static SpinLock s_lock;

        private int _references = 1;
        private ulong _childrenCommitted;

        [KernelAllocates]
        private Quota(Quota parent, in MemoryTerms memory, ulong threads, uint capabilities, CapabilityTable table, SchedGroup group)
        {
            Parent = parent;
            MemoryLimit = memory.Limit;
            MemoryGuaranteed = memory.Guaranteed;
            MemoryHeadroom = memory.Headroom;
            ThreadLimit = threads;
            CapabilityLimit = capabilities;
            Table = table;
            Group = group;
        }

        /// <summary>
        /// Its capability quota, which its table's limit follows while it lives (closing a dead process's table seals it at 0,
        /// so this, not the table, says what goes back to the parent).
        /// </summary>
        public uint CapabilityLimit { get; private set; }

        public Quota Parent { get; }

        public ulong MemoryLimit { get; }

        /// <summary>What is set aside for its own use; none once it is dead.</summary>
        public ulong MemoryGuaranteed { get; private set; }

        /// <summary>What it has to leave free in every ancestor when it takes more than is set aside for it.</summary>
        public ulong MemoryHeadroom { get; }

        public ulong MemoryUsed { get; private set; }

        /// <summary>What nobody else can have: for its own use, and for its children's.</summary>
        public ulong MemoryCommitted => OwnCommitment(MemoryUsed) + _childrenCommitted;

        /// <summary>The most memory that was in use at once, and the most threads (#215): what a program needs, to set its quota by.</summary>
        public ulong MemoryPeak { get; private set; }

        public ulong ThreadsPeak { get; private set; }

        public ulong ThreadLimit { get; private set; }

        public ulong ThreadsUsed { get; private set; }

        public bool IsDead { get; private set; }

        /// <summary>The process's capability table, whose limit is its capability quota; null once it is dead.</summary>
        public CapabilityTable Table { get; private set; }

        /// <summary>The process's scheduling group, whose weight is its CPU quota.</summary>
        public SchedGroup Group { get; }

        /// <summary>A quota with no parent, for a program the kernel starts (QuotaPolicy). The table's limit is its capability quota.</summary>
        [KernelAllocates]
        public static Quota CreateRoot(ulong memory, ulong threads, CapabilityTable table, SchedGroup group) =>
            new(null, new MemoryTerms(memory, 0, 0), threads, table.Limit, table, group);

        /// <summary>
        /// Makes a child's quota: <paramref name="memory"/>, whose limit may be up to this one's and whose guarantee is set
        /// aside here; and, taken from this one's unused part, <paramref name="threads"/>, <paramref name="capabilities"/>
        /// slots in <paramref name="table"/> (the child's, whose limit is set) and <paramref name="weight"/> for
        /// <paramref name="group"/> (the child's, whose weight is set). A child leaves at least as much free as its creator
        /// has to. <see cref="Status.QuotaExceeded"/>, changing nothing, when any part is short; a dead quota gives nothing.
        /// </summary>
        [KernelAllocates]
        public Status TryCarve(in MemoryTerms memory, ulong threads, uint capabilities, uint weight, CapabilityTable table, SchedGroup group, out Quota child)
        {
            child = null;
            var terms = memory.Headroom >= MemoryHeadroom ? memory : new MemoryTerms(memory.Limit, memory.Guaranteed, MemoryHeadroom);
            var state = SpinLock.Acquire(ref s_lock);
            var ok = !IsDead
                && terms.Limit <= MemoryLimit
                && terms.Guaranteed <= terms.Limit
                && HasRoomLocked(terms.Guaranteed, null, 0)
                && ThreadLimit - ThreadsUsed >= threads
                && (Group == null || Group.Weight >= weight + MinimumWeight)
                && CapabilityLimit >= capabilities
                && Table.TrySetLimit(CapabilityLimit - capabilities);
            if (ok)
            {
                CommitLocked(this, terms.Guaranteed);
                ThreadLimit -= threads;
                CapabilityLimit -= capabilities;
                if (Group != null)
                    Group.Weight -= weight;
            }

            SpinLock.Release(ref s_lock, state);
            if (!ok)
                return Status.QuotaExceeded;

            table.TrySetLimit(capabilities);
            group.Weight = weight;
            AddReference();
            child = new Quota(this, terms, threads, capabilities, table, group);
            return Status.Ok;
        }

        /// <summary>
        /// Charges <paramref name="bytes"/> and <paramref name="threads"/>; false, charging nothing, past a limit, without the
        /// headroom, or once dead.
        /// </summary>
        /// <param name="payer">
        /// Who pays for the same bytes now, and is refunded right after this (a move); null for none. What that will free counts
        /// as free, so a move needs no room twice. Until then the ancestors of both count the bytes twice, which refuses others
        /// at worst.
        /// </param>
        public bool TryCharge(ulong bytes, ulong threads, Quota payer = null)
        {
            var state = SpinLock.Acquire(ref s_lock);
            var ok = !IsDead && ThreadLimit - ThreadsUsed >= threads && bytes <= MemoryLimit;
            if (ok)
            {
                var more = OwnCommitment(MemoryUsed + bytes) - OwnCommitment(MemoryUsed);
                var freed = payer == null ? 0 : payer.OwnCommitment(payer.MemoryUsed) - payer.OwnCommitment(payer.MemoryUsed - bytes);
                ok = HasRoomLocked(more, payer, freed);
                if (ok)
                {
                    MemoryUsed += bytes;
                    CommitLocked(Parent, more);
                    ThreadsUsed += threads;
                    if (MemoryUsed > MemoryPeak)
                        MemoryPeak = MemoryUsed;
                    if (ThreadsUsed > ThreadsPeak)
                        ThreadsPeak = ThreadsUsed;
                    _references++;
                }
            }

            SpinLock.Release(ref s_lock, state);
            return ok;
        }

        /// <summary>
        /// Gives back what one <see cref="TryCharge"/> took. A dead quota's threads go up to the nearest live ancestor's limit;
        /// then the charge's reference goes.
        /// </summary>
        public void Refund(ulong bytes, ulong threads)
        {
            var state = SpinLock.Acquire(ref s_lock);
            var before = OwnCommitment(MemoryUsed);
            MemoryUsed -= bytes;
            UncommitLocked(Parent, before - OwnCommitment(MemoryUsed));
            ThreadsUsed -= threads;
            if (IsDead)
            {
                ThreadLimit -= threads;
                GiveUpLocked(threads, 0, 0);
            }

            SpinLock.Release(ref s_lock, state);
            Release();
        }

        /// <summary>
        /// The process has ended and its capabilities are closed: nothing is set aside for it any more, and the unused threads,
        /// every capability slot and the weight go up to the nearest live ancestor. Nothing can be charged afterwards.
        /// </summary>
        public void Die()
        {
            var state = SpinLock.Acquire(ref s_lock);
            if (!IsDead)
            {
                IsDead = true;
                var before = OwnCommitment(MemoryUsed);
                MemoryGuaranteed = 0;
                UncommitLocked(Parent, before - MemoryUsed);
                var threads = ThreadLimit - ThreadsUsed;
                ThreadLimit = ThreadsUsed;
                GiveUpLocked(threads, CapabilityLimit, Group?.Weight ?? 0);
                CapabilityLimit = 0;
                Table = null;
            }

            SpinLock.Release(ref s_lock, state);
        }

        public void AddReference()
        {
            var state = SpinLock.Acquire(ref s_lock);
            _references++;
            SpinLock.Release(ref s_lock, state);
        }

        /// <summary>Drops a reference; the last frees it (a charge's, or its process's) and drops its parent's.</summary>
        public void Release()
        {
            var state = SpinLock.Acquire(ref s_lock);
            var last = --_references == 0;
            SpinLock.Release(ref s_lock, state);
            if (!last)
                return;
            Parent?.Release();
            if (Group != null)
                Kernel.Free(Group);     // every thread that ran in it has been freed: each held a charge
            Kernel.Free(this);
        }

        /// <summary>Limits and use, for QuotaGet.</summary>
        public QuotaInfo Describe()
        {
            var state = SpinLock.Acquire(ref s_lock);
            var info = new QuotaInfo
            {
                MemoryLimit = MemoryLimit,
                MemoryUsed = MemoryUsed,
                MemoryGuaranteed = MemoryGuaranteed,
                MemoryAvailable = AvailableLocked(),
                ThreadLimit = ThreadLimit,
                ThreadsUsed = ThreadsUsed,
                CapabilityLimit = CapabilityLimit,
                CapabilitiesUsed = Table?.Count ?? 0,
                CpuWeight = Group?.Weight ?? 0,
                MemoryPeak = MemoryPeak,
                ThreadsPeak = ThreadsPeak,
                CapabilitiesPeak = Table?.Peak ?? 0,
            };
            SpinLock.Release(ref s_lock, state);
            return info;
        }

        // What its own use of `used` bytes commits.
        private ulong OwnCommitment(ulong used) => used > MemoryGuaranteed ? used : MemoryGuaranteed;

        // Under the lock: whether this quota and every ancestor can commit `bytes` more. `freed` of it is free again at once for `payer` and its ancestors: one that holds
        // both needs only the difference, and where there is none no headroom either, so that a program gets its own memory back from a service whatever is left.
        private bool HasRoomLocked(ulong bytes, Quota payer, ulong freed)
        {
            for (var at = this; at != null; at = at.Parent)
            {
                var more = freed == 0 || !at.IsOrHolds(payer) ? bytes : bytes > freed ? bytes - freed : 0;
                if (more == 0)
                    continue;
                // The headroom is whatever a program asked for: it is only ever compared, never added to.
                var left = at.MemoryLimit > at.MemoryCommitted ? at.MemoryLimit - at.MemoryCommitted : 0;
                if (left < more || (at != this && left - more < MemoryHeadroom))
                    return false;
            }

            return true;
        }

        // Under the lock: the most that one charge could take now.
        private ulong AvailableLocked()
        {
            if (IsDead)
                return 0;
            var least = ulong.MaxValue;
            for (var at = this; at != null; at = at.Parent)
            {
                var left = at.MemoryLimit > at.MemoryCommitted ? at.MemoryLimit - at.MemoryCommitted : 0;
                if (at != this)
                    left = left > MemoryHeadroom ? left - MemoryHeadroom : 0;
                if (left < least)
                    least = left;
            }

            return least + OwnCommitment(MemoryUsed) - MemoryUsed;
        }

        private bool IsOrHolds(Quota other)
        {
            while (other != null && other != this)
                other = other.Parent;
            return other != null;
        }

        private static void CommitLocked(Quota from, ulong bytes)
        {
            for (; from != null && bytes != 0; from = from.Parent)
                from._childrenCommitted += bytes;
        }

        private static void UncommitLocked(Quota from, ulong bytes)
        {
            for (; from != null && bytes != 0; from = from.Parent)
                from._childrenCommitted -= bytes;
        }

        // Under the lock: adds to the nearest live ancestor's limits. A root never dies while anything is charged to its
        // tree except at the very end, when there is no one left to give to.
        private void GiveUpLocked(ulong threads, uint capabilities, uint weight)
        {
            var to = Parent;
            while (to != null && to.IsDead)
                to = to.Parent;
            if (to == null)
                return;
            to.ThreadLimit += threads;
            to.CapabilityLimit += capabilities;
            to.Table.TrySetLimit(to.CapabilityLimit);
            if (to.Group != null)
                to.Group.Weight += weight;
        }
    }
}
