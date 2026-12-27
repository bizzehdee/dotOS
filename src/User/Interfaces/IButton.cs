using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    public enum ButtonKind : byte
    {
        None = 0,
        Power = 1,
        Sleep = 2,
        Lid = 3,
    }

    /// <summary>A power or sleep button, or a lid (#67).</summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IButton
    {
        public const ushort Protocol = 0x0010;

        /// <param name="presses">Since the driver started; for a lid, how often it was opened or closed.</param>
        /// <param name="isClosed">Whether the lid is closed; false for a button. <see cref="Status.WouldBlock"/> until that is known.</param>
        [IpcMethod(1)]
        Status Read(out ButtonKind kind, out uint presses, out bool isClosed);

        /// <summary>
        /// Signals <paramref name="changed"/> whenever <see cref="Read"/> would give something else (#79). One for each session; with more than
        /// four of them the oldest is forgotten.
        /// </summary>
        [IpcMethod(2)]
        Status Watch(Notification changed);
    }
}
