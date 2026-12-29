using System;
using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    /// <summary>What happens to a window (#95).</summary>
    public enum WindowEventKind : byte
    {
        None = 0,
        KeyDown = 1,
        KeyUp = 2,

        /// <summary>A key that is held.</summary>
        KeyRepeat = 3,

        /// <summary>The pointer is at x and y, from the window's corner. Outside it while a button that was pressed in it is held.</summary>
        PointerMove = 4,
        ButtonDown = 5,
        ButtonUp = 6,

        /// <summary>Steps: a positive y towards the user, a positive x to the right.</summary>
        Wheel = 7,

        /// <summary>The pointer is not over it any more.</summary>
        PointerLeft = 8,

        /// <summary>Keys come here from now on.</summary>
        FocusGained = 9,

        /// <summary>No key comes any more, not even the release of one that is held. Also while the owner answers a trusted prompt.</summary>
        FocusLost = 10,
    }

    /// <summary>
    /// An app's session at the Display subsystem (#95), from <see cref="INativeApi.Windows"/>. Its windows have numbers of its own. All of it ends with the app, and gives
    /// <see cref="Status.PeerDied"/> when Display was started again.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IAppDisplay
    {
        public const ushort Protocol = 0x0023;

        public const int MaxTitle = 64;

        /// <summary>Most areas in one <see cref="Present"/>, of <see cref="AreaBytes"/> each: left, top, width and height, two bytes each, the lower first.</summary>
        public const int MaxAreas = 16;
        public const int AreaBytes = 8;
        public const int BytesPerPixel = 4;

        /// <summary>What a window's notification gets: an event waits, or the last picture is on the screen.</summary>
        public const ulong EventBit = 1;
        public const ulong ShownBit = 2;

        /// <summary>The screen, which is the largest that a window can be; <see cref="Status.NotFound"/> while there is none.</summary>
        [IpcMethod(1)]
        Status ScreenSize(out uint width, out uint height);

        /// <summary>A window, which nobody sees before its first <see cref="Present"/>. <see cref="Status.QuotaExceeded"/> when there are too many.</summary>
        [IpcMethod(2)]
        Status Open(string title, Notification changed, out ulong window);

        [IpcMethod(3)]
        Status Close(ulong window);

        [IpcMethod(4)]
        Status SetTitle(ulong window, string title);

        /// <summary>Puts its corner there, or as near as leaves some of it on the screen.</summary>
        [IpcMethod(5)]
        Status Move(ulong window, int x, int y);

        /// <summary>
        /// Another picture, and with it perhaps another size. Rows follow each other without a gap, each pixel four bytes: blue, green, red and one that is not looked at.
        /// </summary>
        /// <param name="buffer">Display's from now on.</param>
        /// <param name="areas">What is different from the last one; empty for everything.</param>
        /// <param name="replaced">The buffer of the last picture, the app's again, or this one when it was refused; an invalid one after the first.</param>
        [IpcMethod(6)]
        Status Present(ulong window, MemoryObject buffer, uint width, uint height, ReadOnlySpan<byte> areas, out MemoryObject replaced);

        /// <summary>The oldest that waits; <see cref="Status.WouldBlock"/> when none does. Of an app that is too slow the oldest are lost.</summary>
        [IpcMethod(7)]
        Status NextEvent(ulong window, out WindowEventKind kind, out KeyCode code, out Modifiers modifiers, out char character, out int x, out int y, out byte button);
    }
}
