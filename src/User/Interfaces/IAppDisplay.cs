using System;
using DotOS.Abi;
using DotOS.Ipc;

namespace DotOS.Interfaces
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

        /// <summary>The person wants the picture to be x wide and y high (#97). The app gives one of that size, or of the nearest that it can.</summary>
        ResizeWanted = 11,

        /// <summary>The person wants it closed (#97). The app closes it, or asks about what is not saved. It has 2 s to take this event before it can be stopped.</summary>
        CloseWanted = 12,

        /// <summary>The last picture is on the screen.</summary>
        Shown = 13,
    }

    /// <summary>What a window is for (#97).</summary>
    public enum WindowKind : byte
    {
        /// <summary>With a frame. The person cannot change its size.</summary>
        Fixed = 0,

        /// <summary>With a frame, and <see cref="WindowEventKind.ResizeWanted"/> comes.</summary>
        Resizable = 1,

        /// <summary>The desktop's alone, as those that follow: below all others, and where it is put does not count.</summary>
        Background = 2,

        /// <summary>At the bottom of the screen, above the others, and none is as large that it needs the place. It never gets the keys.</summary>
        Bar = 3,

        /// <summary>Above all.</summary>
        Popup = 4,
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

        /// <summary>What a window's notification gets: an event waits, or Display has the window no more and <see cref="NextEvent"/> says so.</summary>
        public const ulong EventBit = 1;

        /// <summary>The screen, which is the largest that a window can be; <see cref="Status.NotFound"/> while there is none.</summary>
        [IpcMethod(1)]
        Status ScreenSize(out uint width, out uint height);

        /// <summary>
        /// A window, which nobody sees before its first <see cref="Present"/>. <see cref="Status.QuotaExceeded"/> when there are too many, <see cref="Status.MissingRights"/>
        /// for a kind that is not for apps.
        /// </summary>
        [IpcMethod(2)]
        Status Open(string title, WindowKind kind, Notification changed, out ulong window);

        [IpcMethod(3)]
        Status Close(ulong window);

        [IpcMethod(4)]
        Status SetTitle(ulong window, string title);

        /// <summary>Puts the corner of its picture there, or as near as leaves some of it and all of its title bar's height on the screen. A maximized one stays.</summary>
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
