using System.Runtime.InteropServices;

namespace DotKernel.Hal.Arm64
{
    // What Hal/Arm64/TrapVectors.S saves, lowest address first. 832 bytes, so sp stays 16-byte aligned.
    [StructLayout(LayoutKind.Sequential, Size = 832)]
    internal unsafe struct Arm64TrapFrame
    {
        public fixed ulong X[31];
        public ulong Sp;
        public ulong Elr;
        public ulong Spsr;
        public ulong Esr;
        public ulong Far;
        public ulong Vector;
        private readonly ulong _alignV;    // V must start 16-byte aligned for the stub's stp of q registers

        // V0-V31, 16 bytes each, low half first.
        public fixed ulong V[64];
        public ulong Fpcr;
        public ulong Fpsr;
    }
}
