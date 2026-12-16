using System.Runtime.InteropServices;

namespace DotKernel.Hal.Limine
{
    // The Limine Device Tree Blob request: the firmware's device tree, through the direct map, in
    // bootloader-reclaimable memory. Response stays null where the firmware provides none.
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct DtbRequest
    {
        public ulong Id0;
        public ulong Id1;
        public ulong Id2;
        public ulong Id3;
        public ulong Revision;
        public DtbResponse* Response;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct DtbResponse
    {
        public ulong Revision;
        public byte* Blob;
    }
}
