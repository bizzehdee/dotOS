using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.X64
{
    // Kernel-thread contexts (#23): the switch frame and trampoline are in Hal/X64/Context.S.
    internal sealed unsafe class X64Context : IHalContext
    {
        private X64Context()
        {
        }

        // x64's trap entry tests no bit: an overflow faults into the double fault, which runs on IST1. The
        // shift still describes the stack shape the core lays out.
        public static int StackSizeShift => 14;

        public static ulong PrepareStack(ulong stackTop) => Instructions.ContextPrepare(stackTop);

        public static void Switch(ulong* saveStackPointer, ulong next) => Instructions.ContextSwitch(saveStackPointer, next);
    }
}
