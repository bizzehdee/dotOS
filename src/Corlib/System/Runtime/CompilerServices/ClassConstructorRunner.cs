using Internal.Runtime.CompilerHelpers;

namespace System.Runtime.CompilerServices
{
    // ILC calls these by name before the first access to a type whose static constructor could not be
    // run at compile time. They fail fast until the runtime helpers task (M3); kernel code relies on
    // compile-time preinitialised statics instead.
    internal static unsafe class ClassConstructorRunner
    {
        private static object CheckStaticClassConstructionReturnGCStaticBase(void* context, object gcStaticBase) => FailFast.NotImplemented<object>();

        private static IntPtr CheckStaticClassConstructionReturnNonGCStaticBase(void* context, IntPtr nonGcStaticBase) => FailFast.NotImplemented<IntPtr>();

        private static object CheckStaticClassConstructionReturnThreadStaticBase(void* context, object threadStaticBase) => FailFast.NotImplemented<object>();
    }
}
