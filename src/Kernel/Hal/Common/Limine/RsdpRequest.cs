using System.Runtime.InteropServices;

namespace DotKernel.Hal.Limine
{
    // The Limine RSDP request. From base revision 4 the address is the RSDP's HHDM (virtual) address,
    // and every ACPI table lies in memory-map regions the direct map covers
    // (.learnings/limine-rsdp-is-virtual-from-revision-4.md). Response stays null without ACPI.
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct RsdpRequest
    {
        public ulong Id0;
        public ulong Id1;
        public ulong Id2;
        public ulong Id3;
        public ulong Revision;
        public RsdpResponse* Response;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RsdpResponse
    {
        public ulong Revision;
        public ulong Address;
    }
}
