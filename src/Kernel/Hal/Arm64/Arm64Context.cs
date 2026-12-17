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

        // SPSR for user mode: EL0t (M = 0) with D, A, I and F clear, so interrupts reach it.
        private const ulong UserSpsr = 0;

        public static void EnterUser(ulong kernelStackTop, ulong programCounter, ulong stackPointer, ulong argument, ulong threadPointer)
        {
            // Built here and copied by the assembly: the top of the stack still holds this call's own frames.
            Arm64TrapFrame frame = default;
            frame.Elr = programCounter;
            frame.Spsr = UserSpsr;
            frame.Sp = stackPointer;
            frame.X[0] = argument;
            Instructions.WriteTpidrEl0(threadPointer);
            Instructions.EnterUser(&frame, kernelStackTop - (ulong)sizeof(Arm64TrapFrame));
        }

        // User code may write TPIDR_EL0 itself, so it is read back on every switch away.
        public static ulong SaveUserThreadPointer(ulong saved) => Instructions.ReadTpidrEl0();

        public static void RestoreUserThreadPointer(ulong value) => Instructions.WriteTpidrEl0(value);

        // A trap from EL0 uses SP_EL1, which the trap exit leaves at the top of the kernel stack: nothing to set.
        public static void SetKernelStackTop(CpuLocal* local, ulong top) => local->KernelStackTop = top;

        public static ElfRules ElfRules => new(183, 0, 0, 1027, true, 16);
    }
}
