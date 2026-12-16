using System.Runtime;
using System.Runtime.CompilerServices;

namespace DotKernel.Hal.Arm64
{
    // The arm64 instructions C# cannot express, implemented in Hal/Arm64/Cpu.S and Semihosting.S.
    internal static class Instructions
    {
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_read32")]
        public static extern uint MmioRead32(nuint address);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_mmio_write32")]
        public static extern void MmioWrite32(nuint address, uint value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_halt_forever")]
        public static extern void HaltForever();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_semihosting_exit")]
        public static extern void SemihostingExit(uint status);
    }
}
