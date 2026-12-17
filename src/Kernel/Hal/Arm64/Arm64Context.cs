using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.Arm64
{
    // Kernel-thread contexts (#23): the switch frame and trampoline are in Hal/Arm64/Context.S.
    internal sealed unsafe class Arm64Context : IHalContext
    {
        private Arm64Context()
        {
        }

        // The bit the trap entry tests (TrapVectors.S / TrapEntry.S), read from the assembly that uses it.
        public static int StackSizeShift => Instructions.KernelStackShift();

        public static ulong PrepareStack(ulong stackTop) => Instructions.ContextPrepare(stackTop);

        public static void Switch(ulong* saveStackPointer, ulong next) => Instructions.ContextSwitch(saveStackPointer, next);
    }
}
