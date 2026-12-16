using System.Runtime.InteropServices;

namespace DotKernel.Hal.X64
{
    // The four registers one CPUID instruction returns, in the order dk_cpuid stores them.
    [StructLayout(LayoutKind.Sequential)]
    internal struct CpuidResult
    {
        public uint Eax;
        public uint Ebx;
        public uint Ecx;
        public uint Edx;
    }
}
