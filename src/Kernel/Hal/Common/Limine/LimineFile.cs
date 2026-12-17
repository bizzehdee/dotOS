using System.Runtime.InteropServices;

namespace DotKernel.Hal.Limine
{
    // The leading fields of Limine's `struct limine_file`, the only ones the kernel reads. Address is
    // an HHDM pointer to the whole file as loaded from disk; Path and String are NUL-terminated HHDM pointers.
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct LimineFile
    {
        public ulong Revision;
        public byte* Address;
        public ulong Size;
        public byte* Path;
        public byte* String;
    }
}
