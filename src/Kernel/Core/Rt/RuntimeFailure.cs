using Internal.Runtime.CompilerHelpers;
using DotKernel.Core.Debug;

namespace DotKernel.Core.Rt
{
    /// <summary>
    /// Where the runtime helpers in <c>Core/Rt</c> go when they cannot carry on (a failed cast, <c>throw</c>, a
    /// fail-fast). The helpers are compiled into the kernel and into user images (#30); each supplies its own
    /// <c>RuntimeFailure</c>. The kernel's panics.
    /// </summary>
    internal static class RuntimeFailure
    {
        public static void Now(string reason) => Panic.Now(reason);

        /// <summary>What is an exception in a user program. The kernel has none, and stops.</summary>
        public static void Throw(ExceptionKind kind, string reason, string firstLabel = null, ulong firstType = 0, string secondLabel = null, ulong secondType = 0)
        {
            if (firstLabel == null)
                Now(reason);
            WithTypes(reason, firstLabel, firstType, secondLabel, secondType);
        }

        public static void WithTypes(string reason, string firstLabel, ulong firstType, string secondLabel = null, ulong secondType = 0) =>
            Panic.WithTypes(reason, firstLabel, firstType, secondLabel, secondType);
    }
}
