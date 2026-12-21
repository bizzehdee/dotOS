using System.Runtime.InteropServices;

namespace DotKernel.Hal.Limine
{
    // The Limine framebuffer request (#55; Limine boot protocol, "Framebuffer Feature"). Response stays null without a
    // framebuffer. Each framebuffer's address is an HHDM (virtual) address, as every Limine pointer is.
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct FramebufferRequest
    {
        public ulong Id0;
        public ulong Id1;
        public ulong Id2;
        public ulong Id3;
        public ulong Revision;
        public FramebufferResponse* Response;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct FramebufferResponse
    {
        public ulong Revision;
        public ulong FramebufferCount;
        public LimineFramebuffer** Framebuffers;
    }

    /// <summary>The fields every response revision has, in the protocol's order.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct LimineFramebuffer
    {
        public ulong Address;
        public ulong Width;
        public ulong Height;
        public ulong Pitch;
        public ushort BitsPerPixel;
        public byte MemoryModel;
        public byte RedMaskSize;
        public byte RedMaskShift;
        public byte GreenMaskSize;
        public byte GreenMaskShift;
        public byte BlueMaskSize;
        public byte BlueMaskShift;
    }
}
