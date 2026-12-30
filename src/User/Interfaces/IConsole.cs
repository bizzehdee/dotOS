using DotOS.Abi;
using DotOS.Ipc;

namespace DotOS.Interfaces
{
    /// <summary>
    /// The Console subsystem (#56, plan §2): text out to every attached device (a UART, later the framebuffer), or through
    /// the kernel's debug log while none is attached; and lines typed on the keyboard, through Input, to the session in the
    /// foreground (the one opened last).
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IConsole
    {
        public const ushort Protocol = 0x0006;

        /// <summary>The shell's badge (#149): opening a session with it replaces the one a crashed shell left open.</summary>
        public const ulong ShellBadge = 2;

        /// <summary>ApiNative's, for <see cref="EndApp"/> (#213).</summary>
        public const ulong ApiNativeBadge = 3;

        [IpcMethod(1)]
        Status Write(string text);

        /// <summary>Admin: writes go to <paramref name="device"/> too, which serves <see cref="IConsoleDevice"/>.</summary>
        [IpcMethod(2)]
        Status AttachDevice(Endpoint device);

        /// <summary>A session, now in the foreground; bit 1 of <paramref name="ready"/> is signalled when a line is waiting.</summary>
        [IpcMethod(3)]
        Status Open(Notification ready, out ulong session);

        /// <summary>The oldest line typed for the session, without its end; <see cref="Status.WouldBlock"/> when none.</summary>
        [IpcMethod(4)]
        Status Read(ulong session, out string line);

        /// <summary>Ends the session; the one opened before it returns to the foreground.</summary>
        [IpcMethod(5)]
        Status Close(ulong session);

        /// <summary>
        /// Prompt role (#60): asks the owner <paramref name="question"/> through the trusted prompt. While it is up, every
        /// other write is held back and keys reach only the prompt; it is framed by a marker Console strips from all other
        /// output. <paramref name="yes"/> is the answer (<c>y</c> or <c>n</c>, then Enter); question and answer are audited.
        /// <see cref="Status.TimedOut"/> when there was none in two minutes, <see cref="Status.WouldBlock"/> while there is another question.
        /// </summary>
        [IpcMethod(6)]
        Status Prompt(string question, out bool yes);

        /// <summary>Display (#94): a key's character, typed while no window had the focus or while a trusted prompt was up.</summary>
        [IpcMethod(7)]
        Status Type(char character);

        /// <summary>Display (#94): whether Console writes to its screen. A Console that was started again does not.</summary>
        [IpcMethod(8)]
        Status HasScreen(out bool hasScreen);

        /// <summary>
        /// Display (#94): writes go to <paramref name="screen"/> too, which serves <see cref="IConsoleScreen"/>, instead of an earlier one. It gets the last text first.
        /// </summary>
        [IpcMethod(9)]
        Status UseScreen(Endpoint screen);

        /// <summary>Display (#98): the answer to the trusted prompt with this number, which it had from <see cref="IConsoleScreen.SetPrompting"/>. <see cref="Status.NotFound"/> when that one is over.</summary>
        [IpcMethod(10)]
        Status Answer(ulong prompt, PromptAnswer answer);

        /// <summary>As <see cref="Prompt"/>, for what an app can be allowed (#213): the owner can also allow it for this time only.</summary>
        [IpcMethod(11)]
        Status Ask(string question, out PromptAnswer answer);

        /// <summary>ApiNative (#213): ends the sessions of the app with this badge, which goes on running but may not use the terminal any more.</summary>
        [IpcMethod(12)]
        Status EndApp(ulong app);
    }

    /// <summary>What the owner says at the trusted prompt (#213).</summary>
    public enum PromptAnswer : byte
    {
        No = 0,
        Yes = 1,

        /// <summary>Only when <see cref="IConsole.Ask"/> asked.</summary>
        OnlyThisTime = 2,
    }

    /// <summary>A text output device Console writes to (#56): a UART driver, later the framebuffer.</summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IConsoleDevice
    {
        public const ushort Protocol = 0x0007;

        [IpcMethod(1)]
        Status Write(string text);
    }
}
