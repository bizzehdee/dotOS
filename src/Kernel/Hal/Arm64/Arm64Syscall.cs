using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.Arm64
{
    // svc #0 from EL0 (#28): a synchronous exception of class 0x15 through the lower-EL vector, with the caller's
    // registers in its Arm64TrapFrame. ELR already holds the instruction after the svc.
    internal sealed unsafe class Arm64Syscall : IHalSyscall
    {
        private Arm64Syscall()
        {
        }

        public static void InitialiseCpu()
        {
        }

        public static ulong Number(TrapFrame* frame) => ((Arm64TrapFrame*)frame)->X[8];

        public static ulong Argument(TrapFrame* frame, int index) =>
            index is >= 0 and <= 5 ? ((Arm64TrapFrame*)frame)->X[index] : 0;

        public static void SetResult(TrapFrame* frame, ulong status, ulong value)
        {
            var f = (Arm64TrapFrame*)frame;
            f->X[0] = status;
            f->X[1] = value;
        }

        public static void ResumeAfterSyscall(TrapFrame* frame)
        {
        }

        public static void SetReturn(TrapFrame* frame, int index, ulong value)
        {
            if (index is >= 0 and <= 6)
                ((Arm64TrapFrame*)frame)->X[index] = value;
        }
    }
}
