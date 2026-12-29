using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    /// <summary>
    /// A display (#55): the boot framebuffer now. Only the Display subsystem gets a session (<see cref="ServiceRoles.Display"/>, #94), since whoever draws can show
    /// a false trusted prompt. The driver checks the framebuffer and hands its memory over; it draws nothing itself.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IDisplayDevice
    {
        public const ushort Protocol = 0x000A;

        /// <summary>Its size in pixels, bytes per row, and bits per pixel: 16, 24 or 32.</summary>
        [IpcMethod(1)]
        Status Geometry(out uint width, out uint height, out uint pitch, out uint bitsPerPixel);

        // 2 and 3 were Fill and WriteRow.

        /// <summary>Where each colour is in a pixel: how many bits it has, at most 8, and from which bit on.</summary>
        [IpcMethod(4)]
        Status Colours(out byte redSize, out byte redShift, out byte greenSize, out byte greenShift, out byte blueSize, out byte blueShift);

        /// <summary>
        /// The framebuffer's memory, to be mapped write-combining. Whoever had it before has it no more: a mapping of theirs is gone, and so is this one when the device goes.
        /// </summary>
        /// <param name="start">Where in it the first pixel is.</param>
        [IpcMethod(5)]
        Status Take(out Capability region, out uint start);
    }
}
