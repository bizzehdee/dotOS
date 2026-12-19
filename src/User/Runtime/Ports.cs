using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DotKernel.Abi;
using DotKernel.Core.Rt;

namespace DotKernel.User.Runtime
{
    /// <summary>
    /// x86 port I/O for drivers (#54): reads and writes the ports the kernel opened to this process with IoPortGrant; any
    /// other port faults and ends the process. Safe to call: the kernel's per-process I/O permission bitmap is the check.
    /// There are no ports on arm64 and riscv64, where every call ends the process with a message.
    /// </summary>
    public static class Ports
    {
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_inb")]
        private static extern uint In8(uint port);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_outb")]
        private static extern void Out8(uint port, uint value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_inw")]
        private static extern uint In16(uint port);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_outw")]
        private static extern void Out16(uint port, uint value);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_inl")]
        private static extern uint In32(uint port);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_outl")]
        private static extern void Out32(uint port, uint value);

        public static byte ReadByte(ushort port) => (byte)In8(port);

        public static void WriteByte(ushort port, byte value) => Out8(port, value);

        public static ushort ReadUInt16(ushort port) => (ushort)In16(port);

        public static void WriteUInt16(ushort port, ushort value) => Out16(port, value);

        public static uint ReadUInt32(ushort port) => In32(port);

        public static void WriteUInt32(ushort port, uint value) => Out32(port, value);

        // Where the port entry points lead on architectures without ports (Runtime/<Arch>/Ports.S).
        [UnmanagedCallersOnly(EntryPoint = "dk_no_port_io")]
        private static void NoPortIo() => RuntimeFailure.Now("port I/O is x86 only");
    }
}
