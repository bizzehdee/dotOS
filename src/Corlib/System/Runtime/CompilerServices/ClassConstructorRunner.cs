using Internal.Runtime;
using Internal.Runtime.CompilerHelpers;

namespace System.Runtime.CompilerServices
{
    // ILC calls these by name before the first access to a type whose static constructor it could not run
    // at compile time (dotnet/runtime v11.0.1, ClassConstructorRunner.cs). The context's first word is the
    // constructor's address, zero once it has run. It is cleared before the call, so an access from inside
    // the constructor proceeds, as recursion on one thread does in .NET. There is no lock: the kernel runs
    // no static constructor at run time (plan §21), so this serves tests and the user runtime's first cut.
    internal static unsafe class ClassConstructorRunner
    {
        // NativeAOT marks fat function pointers with bit 1 (FatFunctionPointerOffset); a constructor's
        // address never has it, and calling one that did would dereference it.
        private const nint FatPointerBit = 2;

        private static object CheckStaticClassConstructionReturnGCStaticBase(nint* context, object gcStaticBase)
        {
            EnsureClassConstructorRun(context);
            return gcStaticBase;
        }

        private static IntPtr CheckStaticClassConstructionReturnNonGCStaticBase(nint* context, IntPtr nonGcStaticBase)
        {
            EnsureClassConstructorRun(context);
            return nonGcStaticBase;
        }

        // riscv64 alone comes here: the others have thread statics behind a TLS slot. Never in the kernel, which has none (plan M3).
        private static object CheckStaticClassConstructionReturnThreadStaticBase(void* moduleData, int typeTlsIndex, nint* context)
        {
            EnsureClassConstructorRun(context);
            return ThreadStatics.GetThreadStaticBaseForType(moduleData, typeTlsIndex);
        }

        private static void EnsureClassConstructorRun(nint* context)
        {
            var constructor = *context;
            if (constructor == 0)
                return;
            if ((constructor & FatPointerBit) != 0)
                FailFast.Now();

            *context = 0;
            if (constructor == (nint)(delegate*<void>)&FailAgain)
            {
                *context = constructor;
                FailAgain();
            }

            try
            {
                ((delegate*<void>)constructor)();
            }
            catch (Exception exception)
            {
                // The type is never used half made: every later access throws, too (#120).
                *context = (nint)(delegate*<void>)&FailAgain;
                throw new TypeInitializationException(null, exception);
            }
        }

        private static void FailAgain() => throw new TypeInitializationException(null, null);
    }
}
