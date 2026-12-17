using System.Runtime.InteropServices;

namespace DotKernel.Hal.Limine
{
    // The Limine MP request (#24): Limine starts every other CPU and parks it until the kernel stores an
    // entry point in its goto_address. The response and the per-CPU info blocks differ per architecture and
    // live in bootloader-reclaimable memory, so each IHalSmp reads its own layout and copies what it keeps.
    // Response stays null if Limine did not answer.
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct MpRequest
    {
        public ulong Id0;
        public ulong Id1;
        public ulong Id2;
        public ulong Id3;
        public ulong Revision;
        public byte* Response;
        public ulong Flags;
    }
}
