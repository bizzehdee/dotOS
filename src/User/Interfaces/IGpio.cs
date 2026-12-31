using DotOS.Abi;
using DotOS.Ipc;

namespace DotOS.Interfaces
{
    /// <summary>What a pin does (#131).</summary>
    public enum PinMode : byte
    {
        Input = 0,

        Output = 1,

        /// <summary>It belongs to another device of the board, such as a UART.</summary>
        Device = 2,
    }

    /// <summary>What an input reads while nothing drives it (#131).</summary>
    public enum PinPull : byte
    {
        None = 0,

        Down = 1,

        Up = 2,
    }

    /// <summary>
    /// The pins on a board's header (#131), by the numbers that its maker gives them. For the system's own programs. A pin that is not on the header is
    /// <see cref="Status.NotFound"/>.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IGpio
    {
        public const ushort Protocol = 0x0026;

        /// <summary>The first pin on the header, and the last.</summary>
        [IpcMethod(1)]
        Status GetPins(out uint first, out uint last);

        /// <param name="isHigh">The level on the pin now, whatever drives it.</param>
        [IpcMethod(2)]
        Status Read(uint pin, out PinMode mode, out bool isHigh);

        /// <summary>From now on something outside drives the pin. <see cref="Status.AlreadyExists"/> for one that is <see cref="PinMode.Device"/>.</summary>
        [IpcMethod(3)]
        Status MakeInput(uint pin, PinPull pull);

        /// <summary>Drives the pin, from the start with this level. <see cref="Status.AlreadyExists"/> as above.</summary>
        [IpcMethod(4)]
        Status MakeOutput(uint pin, bool isHigh);
    }
}
