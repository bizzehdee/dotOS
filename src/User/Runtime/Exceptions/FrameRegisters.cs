using System.Runtime.InteropServices;

namespace DotOS.User.Runtime.Exceptions
{
    /// <summary>
    /// The registers of one frame on a thread's stack (#120), numbered as the architecture's DWARF data numbers them: on x64 and riscv64 and arm64 the general ones
    /// from 0, the floating-point ones from 32 (riscv64) or 64 (arm64). Only those that a call keeps mean anything in the frames above the first. The
    /// assembly in <c>Exceptions.S</c> reads and writes it, so its layout is fixed.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct FrameRegisters
    {
        public const int Count = 96;

        /// <summary>Where the frame goes on: after the call that it is in.</summary>
        public ulong Pc;

        public fixed ulong Values[Count];
    }
}
