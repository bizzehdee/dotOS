using DotKernel.Core.Threading;

namespace DotKernel.Core.Time
{
    // A periodic tick, made by re-arming the one-shot timer from its own interrupt. Each tick may ask the
    // scheduler to preempt (#23); the fair scheduler (#26) replaces it with tickless deadlines.
    internal static class Tick
    {
        public const ulong PeriodNanoseconds = 10_000_000;

        private static bool s_running;

        public static ulong Count { get; private set; }

        public static void Start()
        {
            s_running = true;
            HalTimer.ArmOneShot(PeriodNanoseconds);
        }

        public static void Stop()
        {
            s_running = false;
            HalTimer.Disarm();
        }

        // From the timer interrupt, with interrupts masked.
        public static void OnTimer()
        {
            Count++;
            if (s_running)
                HalTimer.ArmOneShot(PeriodNanoseconds);
            Scheduler.OnTick();
        }
    }
}
