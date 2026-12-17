using DotKernel.Core.Smp;
using DotKernel.Core.Threading;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Time
{
    // A periodic tick per CPU, made by re-arming that CPU's one-shot timer from its own interrupt (#24). Each
    // tick may ask the scheduler to preempt (#23); the fair scheduler (#26) replaces it with tickless deadlines.
    internal static unsafe class Tick
    {
        public const ulong PeriodNanoseconds = 10_000_000;

        private static Counts s_counts;

        /// <summary>This CPU's ticks so far.</summary>
        public static ulong Count
        {
            get
            {
                var state = HalCpu.SaveAndDisableInterrupts();
                var count = s_counts.Ticks[Index];
                HalCpu.RestoreInterrupts(state);
                return count;
            }
        }

        /// <summary>Starts this CPU's tick.</summary>
        public static void Start()
        {
            var state = HalCpu.SaveAndDisableInterrupts();
            s_counts.Running[Index] = 1;
            HalTimer.ArmOneShot(PeriodNanoseconds);
            HalCpu.RestoreInterrupts(state);
        }

        /// <summary>Stops this CPU's tick.</summary>
        public static void Stop()
        {
            var state = HalCpu.SaveAndDisableInterrupts();
            s_counts.Running[Index] = 0;
            HalTimer.Disarm();
            HalCpu.RestoreInterrupts(state);
        }

        // From the timer interrupt, with interrupts masked.
        public static void OnTimer()
        {
            var index = Index;
            s_counts.Ticks[index]++;
            if (s_counts.Running[index] != 0)
                HalTimer.ArmOneShot(PeriodNanoseconds);
            Scheduler.OnTick();
        }

        // Before per-CPU data exists only the boot CPU runs, as CPU 0 here.
        private static int Index => Cpus.Ready ? Cpus.CurrentIndex : 0;

        private struct Counts
        {
            public fixed ulong Ticks[IHalSmp.MaxCpus];
            public fixed byte Running[IHalSmp.MaxCpus];
        }
    }
}
