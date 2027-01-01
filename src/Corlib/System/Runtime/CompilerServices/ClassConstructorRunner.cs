using Internal.Runtime;
using Internal.Runtime.CompilerHelpers;
using Internal.Runtime.Threading;
using System.Threading;

namespace System.Runtime.CompilerServices
{
    // ILC calls these by name before the first access to a type whose static constructor it could not run
    // at compile time (dotnet/runtime v11.0.1, ClassConstructorRunner.cs). The context's first word is the
    // constructor's address, zero once it has run. Whoever comes meanwhile waits (#250), but for the thread that runs it
    // and one that would wait for itself that way: those see the class half made, as in .NET. Only user programs run
    // static constructors; the kernel does not link with one (plan §21), as it has no Host.
    internal static unsafe class ClassConstructorRunner
    {
        private const nint FatPointerBit = 2;       // FatFunctionPointerOffset

        private static Gate s_gate;
        private static Step* s_running;             // under the gate, as the next one
        private static Step* s_waiting;
        private static int s_ended;                 // changes with each that ends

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
            if (Volatile.Read(ref *(long*)context) == 0)
                return;
            var step = new Step { Context = context, Thread = Mark.OfThisThread() };
            if (!TryBegin(&step))
                return;

            var constructor = *context;
            nint after = 0;
            try
            {
                // NativeAOT marks fat function pointers with a bit, which a constructor's address never has.
                if ((constructor & FatPointerBit) != 0)
                    FailFast.Now();
                ((delegate*<void>)constructor)();
            }
            catch (Exception exception)
            {
                // The type is never used half made: every later access throws, too (#120).
                after = (nint)(delegate*<void>)&FailAgain;
                if (constructor == after)
                    throw;
                throw new TypeInitializationException(null, exception);
            }
            finally
            {
                End(&step, after);
            }
        }

        /// <summary>True when this thread has to run it now; false when it may go on without.</summary>
        private static bool TryBegin(Step* step)
        {
            s_gate.Enter();
            while (*step->Context != 0)
            {
                var running = Find(s_running, step->Context);
                if (running == null)
                {
                    step->Next = s_running;
                    s_running = step;
                    s_gate.Exit();
                    return true;
                }

                if (WaitsForThis(running, step->Thread))
                    break;
                step->Next = s_waiting;
                s_waiting = step;
                var seen = s_ended;
                s_gate.Exit();
                Host.SleepOn(ref s_ended, seen, 0);
                s_gate.Enter();
                Remove(ref s_waiting, step);
            }

            s_gate.Exit();
            return false;
        }

        private static void End(Step* step, nint after)
        {
            s_gate.Enter();
            Remove(ref s_running, step);
            // What the constructor wrote is there before this is.
            Volatile.Write(ref *(long*)step->Context, after);
            s_ended++;
            var wakes = s_waiting != null;
            s_gate.Exit();
            if (wakes)
                Host.Wake(ref s_ended, int.MaxValue);
        }

        // Whether that constructor's thread is this one, or waits for one of this one's.
        private static bool WaitsForThis(Step* running, nint thread)
        {
            while (running != null)
            {
                if (running->Thread == thread)
                    return true;
                var waiting = s_waiting;
                while (waiting != null && waiting->Thread != running->Thread)
                    waiting = waiting->Next;
                running = waiting == null ? null : Find(s_running, waiting->Context);
            }

            return false;
        }

        private static Step* Find(Step* first, nint* context)
        {
            while (first != null && first->Context != context)
                first = first->Next;
            return first;
        }

        private static void Remove(ref Step* first, Step* step)
        {
            if (first == step)
            {
                first = step->Next;
                return;
            }

            var before = first;
            while (before->Next != step)
                before = before->Next;
            before->Next = step->Next;
        }

        private static void FailAgain() => throw new TypeInitializationException(null, null);

        /// <summary>A thread that runs a constructor or waits for one, on its stack and in one of the two lists.</summary>
        private struct Step
        {
            public nint* Context;
            public nint Thread;
            public Step* Next;
        }

        // A class of its own, without a constructor: to ask for it must not lead back here.
        private static class Mark
        {
            [ThreadStatic]
            private static int t_mark;

            /// <summary>An address that is this thread's alone.</summary>
            public static nint OfThisThread() => (nint)Unsafe.AsPointer(ref t_mark);
        }
    }
}
