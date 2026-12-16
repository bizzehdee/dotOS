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

        // The read-only data segment (.rodata to .eh_frame) and the writable one (.data and .bss), each
        // starting on a page, for mapping the image with the right permissions (M2 #13).
        public nuint ReadOnlyStart;
        public nuint ReadOnlyEnd;
        public nuint WritableStart;
        public nuint WritableEnd;
    }
}
