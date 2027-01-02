using System.Runtime.CompilerServices;
using System.Threading;
using DotOS.User.Runtime;
using Thread = DotOS.User.Runtime.Thread;

namespace DotOS.Tests.DebugApp
{
    /// <summary>
    /// The app under the debugger (#61). Three threads pass the same lines over and over, for breakpoints (#195), and count how often they
    /// came and went. The first thread waits until the debugger sets <see cref="s_mustFault"/>, and then faults on purpose, for the
    /// debugger to see. With no debugger the app ends by itself, with 0.
    /// </summary>
    public static class Program
    {
        private const ulong LookMilliseconds = 50;
        private const ulong LifetimeNanoseconds = 400_000_000_000;
        private const int Workers = 3;

        // Null, but a writable static, so the compiler cannot prove it and drop the read.
        private static Holder s_nothing = null;
        private static volatile int s_mustFault;
        private static int s_passed;
        private static volatile int s_input = 21;
        private static volatile int s_began;
        private static volatile int s_last;

        public static int Main()
        {
            // Only the debugger sets it. A field that the program never writes is a constant to the compiler, which drops what depends on it.
            s_mustFault = s_passed;
            for (var i = 0; i < Workers; i++)
                Thread.Start(Work);
            Debug.Print("waiting for a debugger");
            var end = Clock.MonotonicNanoseconds + LifetimeNanoseconds;
            while (Clock.MonotonicNanoseconds < end)
            {
                Thread.Sleep(LookMilliseconds);
                if (s_mustFault == 0)
                    continue;
                Debug.Print("was told to fault after " + (s_passed > 0 ? "passes" : "nothing"));
                return s_nothing.Value;
            }

            Debug.Print("nobody told it to fault");
            return 0;
        }

        private static void Work()
        {
            while (true)
            {
                Round(s_input);
                Thread.Sleep(1);
            }
        }

        // The writes to volatile fields keep the compiler from merging the lines, so that each can be stopped at.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Round(int value)
        {
            s_began = value;
            s_last = Twice(value);
            Interlocked.Add(ref s_passed, 1);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int Twice(int value)
        {
            s_began = value + 1;
            return value + value;
        }

        private sealed class Holder
        {
            public int Value = 1;
        }
    }
}
