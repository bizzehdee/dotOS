using System.Runtime;
using DotKernel.Core.Debug;

namespace DotKernel.Core.Rt
{
    // `throw`: the kernel has no exception dispatch, so a thrown exception is a panic naming its type
    // (plan §20, "No exception unwinding in the kernel"). `catch` clauses are build errors (plan §21).
    internal static unsafe class Exceptions
    {
        [RuntimeExport("RhpThrowEx")]
        private static void Throw(object exception)
        {
            var type = exception == null ? null : CastHelpers.TypeOf(exception);
            Panic.WithTypes("unhandled exception", "type", (ulong)type);
        }
    }
}
