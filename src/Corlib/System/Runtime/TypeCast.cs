using System.Runtime.CompilerServices;

namespace System.Runtime
{
    // Casting helpers ILC calls by name; the IL scanner roots the cast and instance checks in every image,
    // used or not. The kernel implements them over MethodTables (Kernel/Core/Rt/CastHelpers.cs), and they
    // reach it through [RuntimeImport]. A failed cast or array store panics there.
    internal static unsafe class TypeCast
    {
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("DkIsInstanceOf")]
        private static extern object IsInstanceOf(void* targetType, object obj);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("DkCheckCast")]
        private static extern object CheckCast(void* targetType, object obj);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("DkStelemRef")]
        private static extern void StoreElement(object array, nint index, object obj);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("DkLdelemaRef")]
        private static extern void* ElementAddress(object array, nint index, void* elementType);

        internal static object IsInstanceOfAny(void* targetType, object obj) => IsInstanceOf(targetType, obj);
        internal static object IsInstanceOfInterface(void* targetType, object obj) => IsInstanceOf(targetType, obj);
        internal static object IsInstanceOfClass(void* targetType, object obj) => IsInstanceOf(targetType, obj);
        internal static bool IsInstanceOfException(void* targetType, object obj) => IsInstanceOf(targetType, obj) != null;
        internal static object CheckCastAny(void* targetType, object obj) => CheckCast(targetType, obj);
        internal static object CheckCastInterface(void* targetType, object obj) => CheckCast(targetType, obj);
        internal static object CheckCastClass(void* targetType, object obj) => CheckCast(targetType, obj);
        internal static object CheckCastClassSpecial(void* targetType, object obj) => CheckCast(targetType, obj);

        // Stores into and element addresses of arrays of references, which must check array covariance.
        internal static void StelemRef(object[] array, nint index, object obj) => StoreElement(array, index, obj);

        internal static ref object LdelemaRef(object[] array, nint index, void* elementType)
            => ref Unsafe.AsRef<object>(ElementAddress(array, index, elementType));
    }
}
