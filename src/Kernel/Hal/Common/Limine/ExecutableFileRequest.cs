using System.Runtime.InteropServices;

namespace DotKernel.Hal.Limine
{
    // The Limine Executable File request; Response stays null if Limine did not answer it.
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct ExecutableFileRequest
    {
        public ulong Id0;
        public ulong Id1;
        public ulong Id2;
        public ulong Id3;
        public ulong Revision;
        public ExecutableFileResponse* Response;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct ExecutableFileResponse
    {
        public ulong Revision;
        public LimineFile* ExecutableFile;
    }
}
