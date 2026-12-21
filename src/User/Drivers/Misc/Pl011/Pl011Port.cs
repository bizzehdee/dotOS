using DotKernel.Drivers;

namespace DotKernel.Drivers.Pl011
{
    /// <summary>
    /// A PL011's transmit side (#55; Arm PrimeCell UART (PL011) Technical Reference Manual, register summary). The rate
    /// stays as the firmware set it, since the reference clock is not known here; receive and interrupts stay off.
    /// </summary>
    internal sealed class Pl011Port
    {
        private const ulong Data = 0x00;
        private const ulong Flags = 0x18;
        private const ulong LineControl = 0x2C;
        private const ulong Control = 0x30;
        private const ulong InterruptMask = 0x38;
        private const ulong InterruptClear = 0x44;
        private const uint TransmitFull = 1 << 5;
        private const uint Busy = 1 << 3;
        private const uint EightBitsWithFifos = 0x70;          // WLEN 0b11, FEN
        private const uint EnableWithTransmit = 0x101;         // UARTEN, TXE
        private const uint AllInterrupts = 0x7FF;

        /// <summary>How many times a wait reads the flags before going on anyway.</summary>
        public const int MaxPolls = 100000;

        private readonly RegisterBlock _registers;

        public Pl011Port(RegisterBlock registers) => _registers = registers;

        /// <summary>8N1 with FIFOs, transmit on, interrupts masked; disabled while it changes, as the manual requires.</summary>
        public void Initialise()
        {
            _registers.Write32(Control, 0);
            for (var i = 0; i < MaxPolls && (_registers.Read32(Flags) & Busy) != 0; i++)
            {
            }

            _registers.Write32(InterruptMask, 0);
            _registers.Write32(InterruptClear, AllInterrupts);
            _registers.Write32(LineControl, EightBitsWithFifos);
            _registers.Write32(Control, EnableWithTransmit);
        }

        /// <summary>Sends <paramref name="value"/> once the transmit FIFO has room.</summary>
        public void Write(byte value)
        {
            for (var i = 0; i < MaxPolls && (_registers.Read32(Flags) & TransmitFull) != 0; i++)
            {
            }

            _registers.Write32(Data, value);
        }
    }
}
