using System.Runtime.InteropServices;

namespace DotKernel.Hal
{
    // The block in Hal/Common/ImageLayout.S, field for field: addresses the linker fills in.
    [StructLayout(LayoutKind.Sequential)]
    internal struct ImageLayout
    {
        public nuint BootStackBase;
        public nuint BootStackTop;
    }
}
