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

        // A BCL member's unhandled failure (a missing key, a bad argument): the reason, then the process ends.
        [RuntimeExport("dk_fail")]
        private static void Fail(string reason) => RuntimeFailure.Now(reason);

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
    }
}
