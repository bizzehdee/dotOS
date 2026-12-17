using System.Runtime.InteropServices;

namespace DotKernel.Hal.Limine
{
    // The Limine Module request (#30); Response stays null if limine.conf names no module.
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct ModuleRequest
    {
        public ulong Id0;
        public ulong Id1;
        public ulong Id2;
        public ulong Id3;
        public ulong Revision;
        public ModuleResponse* Response;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct ModuleResponse
    {
        public ulong Revision;
        public ulong ModuleCount;
        public LimineFile** Modules;
    }
}
