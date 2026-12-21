using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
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
