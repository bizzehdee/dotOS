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
            Runner = owner;
            Group = group;
        }

        public object Owner { get; }

        /// <summary>
        /// The thread that runs on it: its owner, or a server it is lent to for a call (#39), which then runs in the owner's
        /// group, on its weight and budget. Changed only while the entity is on no queue but as the running one of its CPU.
        /// </summary>
        public object Runner { get; set; }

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

        /// <summary>
        /// The CPU whose queue holds it, or where it last ran; -1 before it first runs. Whoever finds the entity takes the lock
        /// of the CPU it names and looks again, so it changes only under that lock, or while no other CPU can reach the entity
        /// (#157).
        /// </summary>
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

        /// <summary>When it last moved to take turns.</summary>
        internal long TurnAt;

        internal SchedEntity Next;
        internal SchedEntity Previous;
    }
}
