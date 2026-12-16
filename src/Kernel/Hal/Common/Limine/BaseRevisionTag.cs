using System.Runtime.InteropServices;

namespace DotKernel.Hal.Limine
{
    // The Limine protocol's base revision tag: two magic values, then the requested revision.
    [StructLayout(LayoutKind.Sequential)]
    internal struct BaseRevisionTag
    {
        public ulong Magic;
        // Limine overwrites the second magic value with the revision it actually used.
        public ulong LoadedRevision;
        // Limine sets this to 0 when it supports the requested revision.
        public ulong RequestedRevision;

        public bool IsSupported => RequestedRevision == 0;
    }
}
