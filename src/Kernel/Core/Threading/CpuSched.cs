using DotKernel.Core.Mm;
using DotKernel.Core.Sched;
using DotKernel.Core.Sync;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Threading
{
    /// <summary>One CPU's scheduling state (#26), all under <see cref="Lock"/>.</summary>
    internal sealed unsafe class CpuSched
    {
        // Taken with interrupts masked; two at once only in CPU-index order, or with TryAcquire.
        internal SpinLock Lock;

        [KernelAllocates]
        public CpuSched(int cpu, int cpus)
        {
            Cpu = cpu;
            Queue = new RunQueue(cpu);
            Views = new CpuView[cpus];
            WakeElsewhere = new KernelThread[ExpiryBatch];
        }

        public int Cpu { get; }

        public RunQueue Queue { get; }

        /// <summary>Scratch for placement and balancing decisions made on this CPU.</summary>
        public CpuView[] Views { get; }

        public CpuLocal* Local { get; set; }

        /// <summary>The thread on the CPU: one with an entity, or <see cref="Idle"/>.</summary>
        public KernelThread Current { get; set; }

        public KernelThread Idle { get; set; }

        /// <summary>The user address space this CPU translates through, or null for the kernel's alone (#29).</summary>
        public AddressSpace ActiveSpace { get; set; }

        /// <summary>The process whose program ran here last, 0 for none: its branches may still be in the predictors (#113).</summary>
        public uint LastProgram { get; set; }

        /// <summary>A thread that exited here, whose stack the next thread to run here frees.</summary>
        public KernelThread Exited { get; set; }

        /// <summary>A thread switched out here that its affinity no longer allows here, which the next thread to run here places elsewhere.</summary>
        public KernelThread Displaced { get; set; }

        /// <summary>
        /// A thread handed an entity here that its affinity keeps off this CPU (#39), or given its entity back by a server that
        /// exited here (#40), which the next thread to run here places.
        /// </summary>
        public KernelThread HandedOver { get; set; }

        /// <summary>A caller holding its own entity whose call a server's exit here ended (#40), which the next thread to run here wakes.</summary>
        public KernelThread Abandoned { get; set; }

        /// <summary>
        /// An entity parked here by a thread that blocked to lend it (<see cref="LoanFrom"/>), which the next thread to run here
        /// publishes to <see cref="LoanTo"/> once its lender's switch out is complete (#39).
        /// </summary>
        public SchedEntity LoanEntity { get; set; }

        public KernelThread LoanFrom { get; set; }

        public KernelThread LoanTo { get; set; }

        /// <summary>Sleeping threads, earliest wake-up first (KernelThread.NextSleeper).</summary>
        public KernelThread Sleepers { get; set; }

        public long NextBalance { get; set; }

        /// <summary>When its timer goes off next, or 0 when it is off (#102). For the CPU itself, interrupts masked.</summary>
        public long TimerDue { get; set; }

        /// <summary>The CPU has stopped (#101): nothing is queued on it until it is back.</summary>
        public bool IsGone { get; set; }

        /// <summary>Timer interrupts this CPU has taken (for the tickless check).</summary>
        public long TimerInterrupts { get; set; }

        /// <summary>Sleepers due on this CPU's timer that may not run here or are away from home (#103), placed once its lock is released.</summary>
        public KernelThread[] WakeElsewhere { get; }

        private const int ExpiryBatch = 16;
    }
}
