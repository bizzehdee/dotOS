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

        // The page at the start of the writable segment that holds values set once early in boot (the
        // stack cookie); the kernel's own page tables map it read-only.
        public nuint ReadOnlyAfterBootStart;
        public nuint ReadOnlyAfterBootEnd;

        // ILC's module header, which lists the sections the runtime helpers read (Core/Rt/ReadyToRunHeader.cs).
        public nuint ReadyToRunHeader;

        // __security_cookie (Hal/Common/StackCookie.S), in the read-only-after-boot page.
        public nuint SecurityCookie;

        // Where a CPU reports a kernel stack overflow (Hal/Common/BootStack.S).
        public nuint EmergencyStackBase;
        public nuint EmergencyStackTop;

        // Where the linker put TextStart: what the symbol table and a debugger go by (#105).
        public nuint LinkedTextStart;

        // How far Limine moved the image.
        public readonly nuint Slide => TextStart - LinkedTextStart;
    }
}
