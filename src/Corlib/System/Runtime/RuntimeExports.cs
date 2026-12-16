using System.Runtime.CompilerServices;

namespace System.Runtime
{
    // ILC calls these by name for boxing and unboxing. The kernel implements them (Kernel/Core/Rt/
    // CastHelpers.cs); a value reaches it by address, which is safe because the kernel has no moving GC.
    internal static unsafe class RuntimeExports
    {
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("DkBox")]
        private static extern object Box(void* methodTable, void* data);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("DkUnbox")]
        private static extern void* Unbox(void* methodTable, object obj);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("DkUnboxNullable")]
        private static extern void UnboxNullable(void* data, void* methodTable, object obj);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("DkUnboxTypeTest")]
        private static extern void UnboxTypeTest(void* type, void* boxType);

        public static object RhBox(void* methodTable, ref byte data) => Box(methodTable, Unsafe.AsPointer(ref data));

        public static ref byte RhUnbox2(void* unboxToMethodTable, object obj) => ref Unsafe.AsRef<byte>(Unbox(unboxToMethodTable, obj));

        public static void RhUnboxNullable(ref byte data, void* unboxToMethodTable, object obj)
            => UnboxNullable(Unsafe.AsPointer(ref data), unboxToMethodTable, obj);

        public static void RhUnboxTypeTest(void* type, void* boxType) => UnboxTypeTest(type, boxType);
    }
}
