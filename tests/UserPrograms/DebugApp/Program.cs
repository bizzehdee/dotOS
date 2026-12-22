using DotKernel.User.Runtime;

namespace DotKernel.Tests.DebugApp
{
    /// <summary>
    /// The app under the debugger (#61). A second thread only counts. The first looks at the clock every 50 ms: a gap of
    /// several seconds means a debugger stopped the app, and once it runs again it faults on purpose, for the debugger to
    /// see. With no debugger it ends by itself, with 0.
    /// </summary>
    public static class Program
    {
        private const ulong LookMilliseconds = 50;
        private const ulong StoppedNanoseconds = 4_000_000_000;
        private const ulong LifetimeNanoseconds = 240_000_000_000;

        // Null, but a writable static, so the compiler cannot prove it and drop the read.
        private static Holder s_nothing = null;
        private static volatile uint s_count;

        public static int Main()
        {
            Thread.Start(Count);
            Debug.Print("waiting for a debugger");
            var last = Clock.MonotonicNanoseconds;
            var end = last + LifetimeNanoseconds;
            while (last < end)
            {
                Thread.Sleep(LookMilliseconds);
                var now = Clock.MonotonicNanoseconds;
                if (now - last > StoppedNanoseconds)
                {
                    Debug.Print("was stopped, and faults on purpose");
                    return s_nothing.Value;
                }

                last = now;
            }

            Debug.Print("nobody stopped it");
            return 0;
        }

        private static void Count()
        {
            while (true)
            {
                s_count++;
                Thread.Sleep(LookMilliseconds);
            }
        }

        private sealed class Holder
        {
            public int Value = 1;
        }
    }
}
