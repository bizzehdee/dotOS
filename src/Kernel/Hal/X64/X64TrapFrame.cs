using System.Runtime.InteropServices;

namespace DotKernel.Hal.X64
{
    // What Hal/X64/TrapEntry.S leaves on the stack, lowest address first: CR2 and the general registers
    // pushed by the common path, the vector and error code pushed by the stub (0 when the CPU pushes
    // none), then the CPU's own frame.
    [StructLayout(LayoutKind.Sequential)]
    internal struct X64TrapFrame
    {
        public ulong Cr2;
        public ulong R15;
        public ulong R14;
        public ulong R13;
        public ulong R12;
        public ulong R11;
        public ulong R10;
        public ulong R9;
        public ulong R8;
        public ulong Rbp;
        public ulong Rdi;
        public ulong Rsi;
        public ulong Rdx;
        public ulong Rcx;
        public ulong Rbx;
        public ulong Rax;
        public ulong Vector;
        public ulong ErrorCode;
        public ulong Rip;
        public ulong Cs;
        public ulong Rflags;
        public ulong Rsp;
        public ulong Ss;
    }
}
