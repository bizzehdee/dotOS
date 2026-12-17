namespace DotKernel.Core.Time
{
    // A periodic tick, made by re-arming the one-shot timer from its own interrupt. The scheduler (M5)
    // replaces it with tickless deadlines; until then it is what proves the timer works.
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
        }
    }
}
