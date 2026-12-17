using System.Runtime.InteropServices;

namespace DotKernel.Hal.RiscV64
{
    // What Hal/RiscV64/TrapEntry.S saves, lowest address first: X[n] is register xn (X[0] is zero, X[2]
    // the stack pointer before the trap). 560 bytes, so sp stays 16-byte aligned.
    [StructLayout(LayoutKind.Sequential, Size = 560)]
    internal unsafe struct RiscV64TrapFrame
    {
        public fixed ulong X[32];
        public ulong Sepc;
        public ulong Sstatus;
        public ulong Scause;
        public ulong Stval;
        public fixed ulong F[32];
        public ulong Fcsr;
    }
}
