using System.Runtime;
using DotKernel.Core.Rt;

namespace DotKernel.User.Runtime
{
    /// <summary>What the corlib asks of the user runtime by native symbol (#44), since it cannot name the runtime's types.</summary>
    internal static unsafe class CorlibSupport
    {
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
    }
}
