using System.Runtime;
using System.Threading;
using DotKernel.Core.Rt;
using DotOS.Abi;

namespace DotOS.User.Runtime
{
    /// <summary>What the corlib asks of the user runtime by native symbol (#44), since it cannot name the runtime's types.</summary>
    internal static unsafe class CorlibSupport
    {
        private static int s_processors;        // 0 until somebody asked


        // String.GetHashCode's key, the same for the whole process.
        [RuntimeExport("dk_string_hash_key")]
        private static void StringHashKey(ulong* key)
        {
            var random = (ulong*)Start.Info->Random;
            HashKeys.Derive(random[0], random[1], out key[0], out key[1]);
        }

        // Environment.ProcessorCount (#229). A CPU may come or go between two threads' first questions: both get the same answer.
        [RuntimeExport("dk_processor_count")]
        private static int ProcessorCount()
        {
            var known = Volatile.Read(ref s_processors);
            if (known != 0)
                return known;
            var counted = Syscalls.CpuCount(out var online) == Status.Ok && online != 0 ? (int)online : 1;
            known = Interlocked.CompareExchange(ref s_processors, counted, 0);
            return known != 0 ? known : counted;
        }

        // What tasks need (#231).
        [RuntimeExport("dk_start_background")]
        private static bool StartBackground(System.Action start) => Thread.Start(start, Thread.DefaultStackBytes, isBackground: true) != null;

        // Ok is a wake-up, and WouldBlock that the word had another value: either way the caller looks again.
        [RuntimeExport("dk_sleep_on")]
        private static bool SleepOn(ref int word, int expected, ulong nanoseconds)
        {
            fixed (int* address = &word)
                return Syscalls.FutexWait((uint*)address, (uint)expected, nanoseconds) != Status.TimedOut;
        }

        [RuntimeExport("dk_wake")]
        private static void Wake(ref int word, int threads)
        {
            fixed (int* address = &word)
                Syscalls.FutexWake((uint*)address, (uint)threads, out _);
        }

        [RuntimeExport("dk_now")]
        private static ulong Now() => Clock.MonotonicNanoseconds;
    }
}
