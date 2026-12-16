using Internal.Runtime.CompilerHelpers;

namespace System.Runtime
{
    // ILC calls these by name for boxing and unboxing. They fail fast until the runtime helpers task (M3)
    // implements them; boxing allocates, and the kernel has no allocator yet.
    internal static unsafe class RuntimeExports
    {
        public static object RhBox(void* methodTable, ref byte data) => FailFast.NotImplemented<object>();

        public static ref byte RhUnbox2(void* unboxToMethodTable, object obj)
        {
            FailFast.Now();
            return ref System.Runtime.CompilerServices.Unsafe.NullRef<byte>();
        }

        public static void RhUnboxNullable(ref byte data, void* unboxToMethodTable, object obj) => FailFast.Now();

        public static void RhUnboxTypeTest(void* type, void* boxType) => FailFast.Now();
    }
}
