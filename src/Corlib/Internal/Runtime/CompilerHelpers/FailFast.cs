using System.Runtime;
using System.Runtime.CompilerServices;

namespace Internal.Runtime.CompilerHelpers
{
    // Stops the system when code reaches a path the runtime cannot handle. ILC itself uses the native
    // symbol RhpFallbackFailFast for fail-fast, so the image provides exactly one implementation of it.
    internal static class FailFast
    {
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("RhpFallbackFailFast")]
        internal static extern void Now();

        // What .NET throws here (#120). The user runtime makes the exception and throws it; the kernel panics. It does not return.
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_fail")]
        internal static extern void Because(ExceptionKind kind, string reason);

        internal static T Because<T>(ExceptionKind kind, string reason)
        {
            Because(kind, reason);
            return default;
        }

        internal static T NotImplemented<T>()
        {
            Now();
            return default;
        }
    }
}
