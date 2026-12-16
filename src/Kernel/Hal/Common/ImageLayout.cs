using System.Runtime.InteropServices;

namespace DotKernel.Hal
{
    // The block in Hal/Common/ImageLayout.S, field for field: addresses the linker fills in.
    [StructLayout(LayoutKind.Sequential)]
    internal struct ImageLayout
    {
        public nuint BootStackBase;
        public nuint BootStackTop;

        // The kernel's code, for telling a code address from anything else.
        public nuint TextStart;
        public nuint TextEnd;

        // The loaded .eh_frame section, which the x64 unwinder reads.
        public nuint EhFrameStart;
        public nuint EhFrameEnd;
    }
}
