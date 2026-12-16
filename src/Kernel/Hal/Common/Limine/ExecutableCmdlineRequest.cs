using System.Runtime.InteropServices;

namespace DotKernel.Hal.Limine
{
    // The Limine Executable Command Line request; Response stays null if Limine did not answer it.
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct ExecutableCmdlineRequest
    {
        public ulong Id0;
        public ulong Id1;
        public ulong Id2;
        public ulong Id3;
        public ulong Revision;
        public ExecutableCmdlineResponse* Response;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct ExecutableCmdlineResponse
    {
        public ulong Revision;
        // A NUL-terminated ASCII string.
        public byte* Cmdline;
    }
}
