using System.Runtime.InteropServices;

namespace DotKernel.Hal.Limine
{
    // The Limine HHDM request: the offset at which the higher-half direct map shows physical memory. Response stays null if Limine did not answer it.
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct HhdmRequest
    {
        public ulong Id0;
        public ulong Id1;
        public ulong Id2;
        public ulong Id3;
        public ulong Revision;
        public HhdmResponse* Response;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct HhdmResponse
    {
        public ulong Revision;
        public ulong Offset;
    }
}
