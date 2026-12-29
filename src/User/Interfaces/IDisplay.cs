using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    /// <summary>The Display subsystem (#94, plan §10). Apps have <see cref="IAppDisplay"/>.</summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IDisplay
    {
        public const ushort Protocol = 0x0021;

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
    }

    /// <summary>What Display is to Console (#94): the screen that its text is on.</summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IConsoleScreen
    {
        public const ushort Protocol = 0x0022;

        /// <summary>Text as Console gives it to every device: newline, tab, backspace, and the two sequences around the trusted prompt's label.</summary>
        [IpcMethod(1)]
        Status Write(string text);

        /// <summary>While a trusted prompt is up, the text is above every window and all keys go to Console.</summary>
        [IpcMethod(2)]
        Status SetPrompting(bool isPrompting);
    }
}
