#nullable disable
using DotOS.Abi;
using DotKernel.Core.Sched;
using DotKernel.Core.Sync;
using SpinLock = DotKernel.Core.Sync.SpinLock;

namespace DotKernel.Core.Caps
{
    /// <summary>
    /// A process's quota (#38, D18): memory in bytes and threads, each a limit and an amount used; its capability table's
    /// limit; and its scheduling group's weight. A child's quota is carved from its creator's, whose limits drop by exactly
    /// what it gives, so a tree never holds more than its root was given (decided 2026-12-17). When the process dies its
    /// unused limits go back up to its nearest live ancestor, and so does every later refund, for objects that outlived it.
    /// Reference counted: every charge holds a reference, so a dead quota lives until its last charge is refunded. One
    /// lock for all quotas: charges are not on any hot path. Pure: compiled into the kernel and into tests/Host.
    /// </summary>
    internal sealed class Quota
    {
        private const uint MinimumWeight = 1;

        private static SpinLock s_lock;

        private int _references = 1;

        [KernelAllocates]
        private Quota(Quota parent, ulong memory, ulong threads, uint capabilities, CapabilityTable table, SchedGroup group)
        {
            Parent = parent;
            MemoryLimit = memory;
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

        public ulong MemoryLimit { get; private set; }

        public ulong MemoryUsed { get; private set; }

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
            new(null, memory, threads, table.Limit, table, group);

        /// <summary>
        /// Carves a child's quota: <paramref name="memory"/> bytes, <paramref name="threads"/>, <paramref name="capabilities"/>
        /// slots in <paramref name="table"/> (the child's, whose limit is set) and <paramref name="weight"/> for
        /// <paramref name="group"/> (the child's, whose weight is set), all taken from this one's unused part.
        /// <see cref="Status.QuotaExceeded"/>, changing nothing, when any part is short; a dead quota gives nothing.
        /// </summary>
        [KernelAllocates]
        public Status TryCarve(ulong memory, ulong threads, uint capabilities, uint weight, CapabilityTable table, SchedGroup group, out Quota child)
        {
            child = null;
            var state = SpinLock.Acquire(ref s_lock);
            var ok = !IsDead
                && MemoryLimit - MemoryUsed >= memory
                && ThreadLimit - ThreadsUsed >= threads
                && (Group == null || Group.Weight >= weight + MinimumWeight)
                && CapabilityLimit >= capabilities
                && Table.TrySetLimit(CapabilityLimit - capabilities);
            if (ok)
            {
                MemoryLimit -= memory;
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
            child = new Quota(this, memory, threads, capabilities, table, group);
            return Status.Ok;
        }

        /// <summary>Charges <paramref name="bytes"/> and <paramref name="threads"/>; false, charging nothing, past a limit or once dead.</summary>
        public bool TryCharge(ulong bytes, ulong threads)
        {
            var state = SpinLock.Acquire(ref s_lock);
            var ok = !IsDead && MemoryLimit - MemoryUsed >= bytes && ThreadLimit - ThreadsUsed >= threads;
            if (ok)
            {
                MemoryUsed += bytes;
                ThreadsUsed += threads;
                if (MemoryUsed > MemoryPeak)
                    MemoryPeak = MemoryUsed;
                if (ThreadsUsed > ThreadsPeak)
                    ThreadsPeak = ThreadsUsed;
                _references++;
            }

            SpinLock.Release(ref s_lock, state);
            return ok;
        }

        /// <summary>
        /// Gives back what one <see cref="TryCharge"/> took. On a dead quota the amount goes up to the nearest live
        /// ancestor's limits instead; then the charge's reference goes.
        /// </summary>
        public void Refund(ulong bytes, ulong threads)
        {
            var state = SpinLock.Acquire(ref s_lock);
            MemoryUsed -= bytes;
            ThreadsUsed -= threads;
            if (IsDead)
            {
                MemoryLimit -= bytes;
                ThreadLimit -= threads;
                GiveUpLocked(bytes, threads, 0, 0);
            }

            SpinLock.Release(ref s_lock, state);
            Release();
        }

        /// <summary>
        /// The process has ended and its capabilities are closed: the unused memory and threads, every capability slot and
        /// the weight go up to the nearest live ancestor. Nothing can be charged afterwards.
        /// </summary>
        public void Die()
        {
            var state = SpinLock.Acquire(ref s_lock);
            if (!IsDead)
            {
                IsDead = true;
                var memory = MemoryLimit - MemoryUsed;
                var threads = ThreadLimit - ThreadsUsed;
                MemoryLimit = MemoryUsed;
                ThreadLimit = ThreadsUsed;
                GiveUpLocked(memory, threads, CapabilityLimit, Group?.Weight ?? 0);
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

        // Under the lock: adds to the nearest live ancestor's limits. A root never dies while anything is charged to its
        // tree except at the very end, when there is no one left to give to.
        private void GiveUpLocked(ulong memory, ulong threads, uint capabilities, uint weight)
        {
            var to = Parent;
            while (to != null && to.IsDead)
                to = to.Parent;
            if (to == null)
                return;
            to.MemoryLimit += memory;
            to.ThreadLimit += threads;
            to.CapabilityLimit += capabilities;
            to.Table.TrySetLimit(to.CapabilityLimit);
            if (to.Group != null)
                to.Group.Weight += weight;
        }
    }
}
