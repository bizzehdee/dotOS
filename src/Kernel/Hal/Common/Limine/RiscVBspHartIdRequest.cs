using System.Runtime.InteropServices;

namespace DotKernel.Hal.Limine
{
    // The Limine RISC-V BSP Hart ID request: the boot hart's ID. Answered on riscv64 only. Response stays null if Limine did not answer it.
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct RiscVBspHartIdRequest
    {
        public ulong Id0;
        public ulong Id1;
        public ulong Id2;
        public ulong Id3;
        public ulong Revision;
        public RiscVBspHartIdResponse* Response;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct RiscVBspHartIdResponse
    {
        public ulong Revision;
        public ulong HartId;
    }
}
