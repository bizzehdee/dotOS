using Internal.Runtime.CompilerHelpers;

namespace Internal.Runtime
{
    // ILC calls these by name to find a type's thread-static storage. The kernel bans [ThreadStatic]
    // (plan M3); the user runtime implements them over ELF TLS (plan M8). Until then they fail fast.
    internal static unsafe class ThreadStatics
    {
        internal static object GetThreadStaticBaseForType(void* moduleData, int typeTlsIndex) => FailFast.NotImplemented<object>();

        internal static object GetInlinedThreadStaticBaseSlow(ref object threadStorage) => FailFast.NotImplemented<object>();
    }
}
