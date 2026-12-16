using System.Runtime.InteropServices;

namespace DotKernel.Hal.Limine
{
    // The Limine Memory Map request; Response stays null if Limine did not answer it.
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct MemoryMapRequest
    {
        public ulong Id0;
        public ulong Id1;
        public ulong Id2;
        public ulong Id3;
        public ulong Revision;
        public MemoryMapResponse* Response;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct MemoryMapResponse
    {
        public ulong Revision;
        public ulong EntryCount;
        // EntryCount pointers, each to one entry; Limine sorts the entries by base address.
        public MemoryMapEntry** Entries;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MemoryMapEntry
    {
        public ulong Base;
        public ulong Length;
        public MemoryMapEntryType Type;
    }
}
