using DotOS.Abi;
using DotOS.Ipc;

namespace DotOS.Interfaces
{
    /// <summary>How a window is (#97).</summary>
    [System.Flags]
    public enum WindowStates : byte
    {
        None = 0,

        /// <summary>The keys go to it.</summary>
        Focused = 1,
        Minimized = 2,
        Maximized = 4,
    }

    /// <summary>The Display subsystem (#94, plan §10). Apps have <see cref="IAppDisplay"/>.</summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IDisplay
    {
        public const ushort Protocol = 0x0021;

        /// <summary>What the desktop's notification gets (#97): the windows are not as they were, or the person asks for the launcher. Not one of
        /// <see cref="IAppDisplay"/>'s bits, as its windows can have the same notification.</summary>
        public const ulong WindowsBit = 1 << 8;
        public const ulong LauncherBit = 1 << 9;

        /// <summary>What the notification of <see cref="OpenForApp"/> gets when the person wants the app stopped, as it does not answer.</summary>
        public const ulong StopBit = 1;

        /// <summary>The screen's size in pixels; <see cref="Status.NotFound"/> while there is none.</summary>
        [IpcMethod(1)]
        Status Size(out uint width, out uint height);

        /// <summary>
        /// Only for ApiNative (<see cref="ServiceRoles.AppDisplay"/>, #95): the session of an app, an <see cref="IAppDisplay"/>. Another call for the same app gives the same.
        /// <see cref="Status.WouldBlock"/> while there is no screen yet.
        /// </summary>
        /// <param name="app">Its number, by which it is told from others.</param>
        /// <param name="life">The session goes when this one's owner does.</param>
        [IpcMethod(2)]
        Status OpenForApp(ulong app, string name, Notification life, out Endpoint session);

        /// <summary>
        /// Only for the desktop (<see cref="ServiceRoles.Desktop"/>, #97), as all that follows: from now on it is there instead of the console, which only a trusted prompt
        /// shows. For as long as the owner of <paramref name="changed"/> is there; its windows go with it, and those of apps stay.
        /// </summary>
        [IpcMethod(3)]
        Status AsDesktop(Notification changed);

        /// <summary>
        /// The windows that have a frame, in the order in which they were opened; <see cref="Status.NotFound"/> past the last, and <see cref="Status.PeerDied"/> when
        /// Display does not know the desktop, as it was started again or has another screen.
        /// </summary>
        [IpcMethod(4)]
        Status WindowAt(uint index, out ulong window, out string app, out string title, out WindowStates states);

        /// <summary>Shows it above the others, and gives it the keys.</summary>
        [IpcMethod(5)]
        Status Activate(ulong window);

        [IpcMethod(6)]
        Status Minimize(ulong window);

        /// <summary>As its frame's button does.</summary>
        [IpcMethod(7)]
        Status AskToClose(ulong window);

        /// <summary>Desktop (#98): locks the screen. The person is asked for a PIN first when there is none.</summary>
        [IpcMethod(8)]
        Status LockScreen();

        /// <summary>Desktop (#98): lets the person set another PIN, or remove the lock. Display asks for all of it itself, and nobody learns what is typed.</summary>
        [IpcMethod(9)]
        Status ChangeLock();

        /// <summary>
        /// Only for ApiNative (<see cref="ServiceRoles.AppDisplay"/>, #186): the next window of the system's file dialog is for this app. It gets the keys when the app has them,
        /// and gives them back when it closes. When somebody types elsewhere, it comes below that.
        /// </summary>
        [IpcMethod(10)]
        Status ExpectFileDialog(ulong app);

        /// <summary>
        /// Only for Init (<see cref="ServiceRoles.Admin"/>), before the machine sleeps (#109): locks the screen if there is a PIN. Then the lock is on the screen, and nothing else.
        /// </summary>
        [IpcMethod(11)]
        Status Secure();
    }

    /// <summary>What Display is to Console (#94): the screen that its text is on.</summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IConsoleScreen
    {
        public const ushort Protocol = 0x0022;

        /// <summary>Text as Console gives it to every device: newline, tab, backspace, and the two sequences around the trusted prompt's label.</summary>
        [IpcMethod(1)]
        Status Write(string text);

        /// <summary>
        /// A trusted prompt is up, or none any more with number 0. On the desktop (#98) Display shows the question and gives the answer with
        /// <see cref="IConsole.Answer"/>; without one the text is above every window, and all keys go to Console. With
        /// <paramref name="canBeOnce"/> "only this time" is an answer too (#213).
        /// </summary>
        [IpcMethod(2)]
        Status SetPrompting(ulong prompt, string question, bool canBeOnce);
    }
}
