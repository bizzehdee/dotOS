using Internal.Runtime.CompilerHelpers;

namespace System.Runtime
{
    // ILC's IL scanner roots these casting helpers in every image, used or not. They fail fast until
    // the runtime helpers task (M3) implements them over MethodTables.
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
    }
}
