#nullable disable

namespace DotKernel.Core.Sched
{
    /// <summary>
    /// What the scheduler keeps per thread (#26): class, weights, the EEVDF state, the real-time budget,
    /// affinity and accounting. <see cref="Owner"/> is the thread (a <c>KernelThread</c> in the kernel, a model
    /// thread in the host tests). Every field but the counters is changed only under the lock of the CPU queue
    /// the entity is on.
    /// </summary>
    internal sealed class SchedEntity
    {
        public const ulong AllCpus = 0xFFFF_FFFF_FFFF_FFFF;

        public SchedEntity(object owner, SchedGroup group)
        {
            Owner = owner;
            Group = group;
        }

        public object Owner { get; }

        public SchedGroup Group { get; }

        public SchedClass Class { get; set; } = SchedClass.Fair;

        /// <summary>The thread's own weight within its group, 1024 for nice 0 (<see cref="Weights"/>).</summary>
        public uint Weight { get; set; } = Weights.NiceZero;

        /// <summary>Its EEVDF request length: a shorter slice gets an earlier deadline and so lower latency.</summary>
        public long SliceNanoseconds { get; set; } = FairQueue.BaseSliceNanoseconds;

        /// <summary>Real-time priority, 0 to 99, higher first.</summary>
        public int Priority { get; set; }

        public RtBudget Budget;

        /// <summary>One bit per CPU it may run on.</summary>
        public ulong Affinity { get; set; } = AllCpus;

        /// <summary>The CPU whose queue holds it, or where it last ran; -1 before it first runs.</summary>
        public int Cpu { get; internal set; } = -1;

        public bool IsQueued { get; internal set; }

        /// <summary>Nanoseconds it has run.</summary>
        public long RunTime { get; internal set; }

        /// <summary>How many times another thread took its CPU before it gave it up.</summary>
        public long Preemptions { get; internal set; }

        // EEVDF state, in virtual nanoseconds (wall time × NiceZeroLoad / effective weight).
        internal long VRuntime;
        internal long Deadline;
        internal long VLag;
        internal bool HasRun;

        /// <summary>Weight in fixed point (NiceZeroLoad = nice 0 alone), as last computed from its group's shares.</summary>
        internal long EffectiveWeight;

        /// <summary>That weight scaled down for averaging (≥ 2), as Linux's scale_load_down.</summary>
        internal long AverageWeight;

        /// <summary>The weight it added to its group's runnable total while queued.</summary>
        internal long CountedWeight;

        internal SchedEntity Next;
        internal SchedEntity Previous;
    }
}
