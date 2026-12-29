using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    /// <summary>The Display subsystem (#94, plan §10). Windows come with #95.</summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IDisplay
    {
        public const ushort Protocol = 0x0021;

        /// <summary>The screen's size in pixels; <see cref="Status.NotFound"/> while there is none.</summary>
        [IpcMethod(1)]
        Status Size(out uint width, out uint height);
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
