using System.Runtime;
using System.Runtime.CompilerServices;

namespace Internal.Runtime
{
    // ILC calls these by name to find a type's thread-static storage (dotnet/runtime v11.0.1, ThreadStatics.cs). The
    // kernel bans [ThreadStatic] (plan M3), so only user images reach them, and the user runtime implements them (#42):
    // on x64 and arm64 ILC keeps one storage object per thread behind an ELF TLS slot, and calls the slow path once per
    // thread with that slot; on riscv64 it calls GetThreadStaticBaseForType on every access, with the type's index.
    internal static unsafe class ThreadStatics
    {
        internal static object GetThreadStaticBaseForType(void* moduleData, int typeTlsIndex) => ThreadStaticBase(typeTlsIndex);

        internal static object GetInlinedThreadStaticBaseSlow(ref object threadStorage) => InlinedThreadStaticBase(ref threadStorage);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_thread_static_base")]
        private static extern object ThreadStaticBase(int typeTlsIndex);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_inlined_thread_static_base")]
        private static extern object InlinedThreadStaticBase(ref object threadStorage);
    }
}
