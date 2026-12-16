using System.Runtime;
using System.Runtime.CompilerServices;

namespace DotKernel.Hal.X64
{
    // The x64 instructions C# cannot express, implemented in Hal/X64/Cpu.S.
    internal static class Instructions
    {
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_outb")]
        public static extern void OutByte(ushort port, byte value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_inb")]
        public static extern byte InByte(ushort port);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_halt_forever")]
        public static extern void HaltForever();
    }
}
