namespace DotKernel.Hal.Contracts
{
    /// <summary>The machine around the CPU: early console and emulator control (plan §3.1).</summary>
    internal unsafe interface IHalPlatform
    {
        /// <summary>Prepares the early serial console. Called once, before any <see cref="ConsoleWrite"/>.</summary>
        static abstract void ConsoleInitialise();

        /// <summary>Sends one byte to the early serial console, waiting while the transmitter is full.</summary>
        static abstract void ConsoleWrite(byte value);

        /// <summary>
        /// Makes the serial port the console uses raise its receive interrupt, and says which interrupt
        /// that is. For M4's in-kernel test handler, until drivers arrive (M9). Called after
        /// <see cref="IHalIrq.Initialise"/>; false on a platform without one.
        /// </summary>
        static abstract bool TryStartSerialReceive(PlatformAccess* platform, out IrqLine line);

        /// <summary>Reads one received byte, if the serial port holds one.</summary>
        static abstract bool TryReadSerial(out byte value);

        /// <summary>
        /// Ends QEMU with the exit status for <paramref name="status"/> (33 or 35), then halts. On hardware
        /// without QEMU's test device it only halts.
        /// </summary>
        static abstract void ExitEmulator(EmulatorExit status);
    }
}
