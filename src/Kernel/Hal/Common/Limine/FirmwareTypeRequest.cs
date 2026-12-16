using System.Runtime.InteropServices;

namespace DotKernel.Hal.Limine
{
    // The Limine Firmware Type request; Response stays null if Limine did not answer it.
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct FirmwareTypeRequest
    {
        public ulong Id0;
        public ulong Id1;
        public ulong Id2;
        public ulong Id3;
        public ulong Revision;
        public FirmwareTypeResponse* Response;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FirmwareTypeResponse
    {
        public ulong Revision;
        public ulong FirmwareType;
    }
}
