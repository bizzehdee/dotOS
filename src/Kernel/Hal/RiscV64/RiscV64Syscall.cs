using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.RiscV64
{
    // ecall from U-mode (#28): scause 8, with the caller's registers in its RiscV64TrapFrame. sepc holds the ecall
    // itself, so the return must move past it.
    internal sealed unsafe class RiscV64Syscall : IHalSyscall
    {
        private const ulong EcallBytes = 4;

        private RiscV64Syscall()
        {
        }

        public static void InitialiseCpu()
        {
        }

        public static ulong Number(TrapFrame* frame) => ((RiscV64TrapFrame*)frame)->X[17];

        // a0-a5 are x10-x15.
        public static ulong Argument(TrapFrame* frame, int index) =>
            index is >= 0 and <= 5 ? ((RiscV64TrapFrame*)frame)->X[10 + index] : 0;

        public static void SetResult(TrapFrame* frame, ulong status, ulong value)
        {
            var f = (RiscV64TrapFrame*)frame;
            f->X[10] = status;
            f->X[11] = value;
        }

        public static void ResumeAfterSyscall(TrapFrame* frame) => ((RiscV64TrapFrame*)frame)->Sepc += EcallBytes;

        // a0-a6 are x10-x16.
        public static void SetReturn(TrapFrame* frame, int index, ulong value)
        {
            if (index is >= 0 and <= 6)
                ((RiscV64TrapFrame*)frame)->X[10 + index] = value;
        }
    }
}
