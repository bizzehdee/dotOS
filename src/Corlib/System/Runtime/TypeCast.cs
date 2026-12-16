using Internal.Runtime.CompilerHelpers;

namespace System.Runtime
{
    // Casting helpers ILC calls by name. The IL scanner roots the cast and instance checks in every image,
    // used or not. All of them fail fast until the runtime helpers task (M3) implements them over MethodTables.
    internal static unsafe class TypeCast
    {
        internal static object IsInstanceOfAny(void* targetType, object obj) => FailFast.NotImplemented<object>();
        internal static object IsInstanceOfInterface(void* targetType, object obj) => FailFast.NotImplemented<object>();
        internal static object IsInstanceOfClass(void* targetType, object obj) => FailFast.NotImplemented<object>();
        internal static bool IsInstanceOfException(void* targetType, object obj) => FailFast.NotImplemented<bool>();
        internal static object CheckCastAny(void* targetType, object obj) => FailFast.NotImplemented<object>();
        internal static object CheckCastInterface(void* targetType, object obj) => FailFast.NotImplemented<object>();
        internal static object CheckCastClass(void* targetType, object obj) => FailFast.NotImplemented<object>();
        internal static object CheckCastClassSpecial(void* targetType, object obj) => FailFast.NotImplemented<object>();

        // Stores into and element addresses of arrays of references, which must check array covariance.
        internal static void StelemRef(object[] array, nint index, object obj) => FailFast.Now();

        internal static ref object LdelemaRef(object[] array, nint index, void* elementType)
        {
            FailFast.Now();
            return ref System.Runtime.CompilerServices.Unsafe.NullRef<object>();
        }
    }
}
