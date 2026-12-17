using DotKernel.Core.Smp;
using DotKernel.Core.Threading;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Time
{
    // A 10 ms tick per CPU for the scenarios that count one (tick, spinlock, serial-receive): one of the events
    // the scheduler's one-shot timer is armed for (#26), since the scheduler itself is tickless.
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

        /// <summary>When this CPU's last tick arrived (clock nanoseconds), read in the interrupt that counted it.</summary>
        public static long LastArrival
        {
            get
            {
                var state = HalCpu.SaveAndDisableInterrupts();
                var at = s_counts.Arrival[Index];
                HalCpu.RestoreInterrupts(state);
                return at;
            }
        }

        /// <summary>Starts this CPU's tick.</summary>
        public static void Start()
        {
            var state = HalCpu.SaveAndDisableInterrupts();
            s_counts.Due[Index] = (long)Clock.Nanoseconds + (long)PeriodNanoseconds;
            Arm();
            HalCpu.RestoreInterrupts(state);
        }

        /// <summary>Stops this CPU's tick.</summary>
        public static void Stop()
        {
            var state = HalCpu.SaveAndDisableInterrupts();
            s_counts.Due[Index] = 0;
            if (Scheduler.Ready)
                Scheduler.Rearm();
            else
                HalTimer.Disarm();
            HalCpu.RestoreInterrupts(state);
        }

        /// <summary>When this CPU's next tick is due (nanoseconds), or 0 when its tick is off.</summary>
        public static long NextDue(int cpu) => s_counts.Due[cpu];

        // From the timer interrupt, with interrupts masked: counts the tick if it is due and sets the next a period
        // after this one arrived, as M4's tick did, so ticks are never closer than a period.
        public static void OnTimer(long now)
        {
            var index = Index;
            var due = s_counts.Due[index];
            if (due == 0 || now < due)
                return;
            s_counts.Ticks[index]++;
            s_counts.Arrival[index] = now;
            due = now + (long)PeriodNanoseconds;
            s_counts.Due[index] = due;
            if (!Scheduler.Ready)
                HalTimer.ArmOneShot((ulong)(due - now));
        }

        private static void Arm()
        {
            if (Scheduler.Ready)
                Scheduler.Rearm();
            else
                HalTimer.ArmOneShot(PeriodNanoseconds);
        }

        // Before per-CPU data exists only the boot CPU runs, as CPU 0 here.
        private static int Index => Cpus.Ready ? Cpus.CurrentIndex : 0;

        private struct Counts
        {
            public fixed ulong Ticks[IHalSmp.MaxCpus];
            public fixed long Due[IHalSmp.MaxCpus];
            public fixed long Arrival[IHalSmp.MaxCpus];
        }
    }
}
