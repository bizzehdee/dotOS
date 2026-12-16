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

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_cpuid")]
        public static extern unsafe void Cpuid(uint leaf, uint subleaf, CpuidResult* result);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_cr0")]
        public static extern ulong ReadCr0();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_write_cr0")]
        public static extern void WriteCr0(ulong value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_read_cr4")]
        public static extern ulong ReadCr4();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_write_cr4")]
        public static extern void WriteCr4(ulong value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_xgetbv")]
        public static extern ulong ReadExtendedControlRegister(uint index);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_xsetbv")]
        public static extern void WriteExtendedControlRegister(uint index, ulong value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_rdmsr")]
        public static extern ulong ReadMsr(uint msr);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_wrmsr")]
        public static extern void WriteMsr(uint msr, ulong value);
    }
}
