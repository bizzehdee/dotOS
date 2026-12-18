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

        // A failure with a reason the user runtime prints before it ends the process (#44): what an unhandled exception
        // would be (a missing dictionary key, a bad argument). The kernel never reaches these.
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_fail")]
        internal static extern void Because(string reason);

        internal static T Because<T>(string reason)
        {
            Because(reason);
            return default;
        }

        internal static T NotImplemented<T>()
        {
            Now();
            return default;
        }
    }
}
