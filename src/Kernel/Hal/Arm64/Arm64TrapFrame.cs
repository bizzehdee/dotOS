using System.Runtime.InteropServices;

namespace DotKernel.Hal.Arm64
{
    // What Hal/Arm64/TrapVectors.S saves, lowest address first. 304 bytes, so sp stays 16-byte aligned.
    [StructLayout(LayoutKind.Sequential, Size = 304)]
    internal unsafe struct Arm64TrapFrame
    {
        public fixed ulong X[31];
        public ulong Sp;
        public ulong Elr;
        public ulong Spsr;
        public ulong Esr;
        public ulong Far;
        public ulong Vector;
    }
}
