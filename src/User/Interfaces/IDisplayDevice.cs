using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    /// <summary>
    /// A display (#55): the boot framebuffer now, the Display subsystem's device in M14. Colours are 0xRRGGBB; the driver
    /// packs them into the framebuffer's own format.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IDisplayDevice
    {
        public const ushort Protocol = 0x000A;

        /// <summary>Its size in pixels, bytes per row, and bits per pixel.</summary>
        [IpcMethod(1)]
        Status Geometry(out uint width, out uint height, out uint pitch, out uint bitsPerPixel);

        /// <summary>A rectangle of one colour, clipped to the screen.</summary>
        [IpcMethod(2)]
        Status Fill(uint x, uint y, uint width, uint height, uint rgb);

        /// <summary>
        /// Pixels along row <paramref name="y"/> from <paramref name="x"/>, three bytes each (red, green, blue), clipped to
        /// the screen.
        /// </summary>
        [IpcMethod(3)]
        Status WriteRow(uint x, uint y, byte[] pixels);
    }
}
