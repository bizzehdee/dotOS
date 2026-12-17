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

        // RFLAGS for user mode: IF, and bit 1, which is always set.
        private const ulong UserFlags = 0x202;

        public static void EnterUser(ulong kernelStackTop, ulong programCounter, ulong stackPointer, ulong argument, ulong threadPointer)
        {
            // Built here and copied by the assembly: the top of the stack still holds this call's own frames.
            X64TrapFrame frame = default;
            frame.Rip = programCounter;
            frame.Cs = X64Trap.UserCodeSelector;
            frame.Rflags = UserFlags;
            frame.Rsp = stackPointer;
            frame.Ss = X64Trap.UserDataSelector;
            frame.Rdi = argument;
            Instructions.WriteFsBase(threadPointer);
            Instructions.EnterUser(&frame, kernelStackTop - (ulong)sizeof(X64TrapFrame));
        }

        // User code cannot change its FS base (CR4.FSGSBASE stays off), but reading it back keeps the HAL honest
        // if a later syscall sets it.
        public static ulong SaveUserThreadPointer(ulong saved) => Instructions.ReadFsBase();

        public static void RestoreUserThreadPointer(ulong value) => Instructions.WriteFsBase(value);

        public static void SetKernelStackTop(CpuLocal* local, ulong top)
        {
            local->KernelStackTop = top;
            X64Trap.SetUserEntryStack((int)local->Index, top);
        }

        public static ElfRules ElfRules => new(62, 0, 0, 8, false, 16);
    }
}
