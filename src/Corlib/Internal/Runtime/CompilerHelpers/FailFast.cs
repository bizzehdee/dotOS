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

        internal static T NotImplemented<T>()
        {
            Now();
            return default;
        }
    }
}
