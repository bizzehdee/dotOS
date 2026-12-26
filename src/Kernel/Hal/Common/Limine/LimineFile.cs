using System.Runtime.InteropServices;

namespace DotKernel.Hal.Limine
{
    // Limine's `struct limine_file`, as far as the kernel reads it. Address is
    // an HHDM pointer to the whole file as loaded from disk; Path and String are NUL-terminated HHDM pointers.
    // A UUID is all zeros when there is none; its bytes are in the order that a GPT has them on the disk.
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct LimineFile
    {
        public ulong Revision;
        public byte* Address;
        public ulong Size;
        public byte* Path;
        public byte* String;
        public uint MediaType;
        public uint Unused;
        public uint TftpAddress;
        public uint TftpPort;
        public uint PartitionIndex;
        public uint MbrDiskId;
        public fixed byte GptDiskUuid[16];
        public fixed byte GptPartitionUuid[16];
    }
}
