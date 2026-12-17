using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.RiscV64
{
    // Kernel-thread contexts (#23): the switch frame and trampoline are in Hal/RiscV64/Context.S.
    internal sealed unsafe class RiscV64Context : IHalContext
    {
        private RiscV64Context()
        {
        }

        // The bit the trap entry tests (TrapVectors.S / TrapEntry.S), read from the assembly that uses it.
        public static int StackSizeShift => Instructions.KernelStackShift();

        public static ulong PrepareStack(ulong stackTop) => Instructions.ContextPrepare(stackTop);

        public static void Switch(ulong* saveStackPointer, ulong next) => Instructions.ContextSwitch(saveStackPointer, next);

        // sstatus bits (privileged spec, "Supervisor Status Register"): SPIE becomes SIE at sret, so interrupts are
        // on in user mode; SPP clear returns to U-mode; FS Initial keeps the F and D registers usable; SUM clear.
        private const ulong SstatusSpie = 1UL << 5;
        private const ulong SstatusSpp = 1UL << 8;
        private const ulong SstatusFsMask = 3UL << 13;
        private const ulong SstatusFsInitial = 1UL << 13;
        private const ulong SstatusSum = 1UL << 18;
        private const ulong SstatusSie = 1UL << 1;

        public static void EnterUser(ulong kernelStackTop, ulong programCounter, ulong stackPointer, ulong argument, ulong threadPointer)
        {
            // Built here and copied by the assembly: the top of the stack still holds this call's own frames.
            RiscV64TrapFrame frame = default;
            frame.Sepc = programCounter;
            var status = Instructions.SstatusRead() & ~(SstatusSpp | SstatusSum | SstatusSie | SstatusFsMask);
            frame.Sstatus = status | SstatusSpie | SstatusFsInitial;
            frame.X[2] = stackPointer;
            frame.X[4] = threadPointer;
            frame.X[10] = argument;
            Instructions.EnterUser(&frame, kernelStackTop - (ulong)sizeof(RiscV64TrapFrame));
        }

        // The user's tp is a general register, saved in its trap frame on every entry and restored on the way out.
        public static ulong SaveUserThreadPointer(ulong saved) => saved;

        public static void RestoreUserThreadPointer(ulong value)
        {
        }

        // Read by the trap entry from CpuLocal (TrapEntry.S).
        public static void SetKernelStackTop(CpuLocal* local, ulong top) => local->KernelStackTop = top;

        // e_flags (RISC-V ELF psABI, "File Header"): EF_RISCV_FLOAT_ABI_DOUBLE, and EF_RISCV_RVC, which may be set.
        private const uint DoubleFloatAbi = 0x4;
        private const uint CompressedInstructions = 0x1;

        public static ElfRules ElfRules => new(243, DoubleFloatAbi, DoubleFloatAbi | CompressedInstructions, 3, true, 0);
    }
}
