using System.Runtime.InteropServices;

namespace DotKernel.Hal.Limine
{
    // The Limine date-at-boot request (#55; Limine boot protocol, "Date at Boot Feature"): the UNIX time in seconds, read
    // from the system RTC, at boot. Response stays null without one.
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct DateAtBootRequest
    {
        public ulong Id0;
        public ulong Id1;
        public ulong Id2;
        public ulong Id3;
        public ulong Revision;
        public DateAtBootResponse* Response;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DateAtBootResponse
    {
        public ulong Revision;
        public long Timestamp;
    }
}
