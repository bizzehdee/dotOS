namespace DotKernel.Hal.Contracts
{
    /// <summary>The machine around the CPU: early console and emulator control (plan §3.1).</summary>
    internal interface IHalPlatform
    {
        /// <summary>Prepares the early serial console. Called once, before any <see cref="ConsoleWrite"/>.</summary>
        static abstract void ConsoleInitialise();

        /// <summary>Sends one byte to the early serial console, waiting while the transmitter is full.</summary>
        static abstract void ConsoleWrite(byte value);

        /// <summary>
        /// Ends QEMU with the exit status for <paramref name="status"/> (33 or 35), then halts. On hardware
        /// without QEMU's test device it only halts.
        /// </summary>
        static abstract void ExitEmulator(EmulatorExit status);
    }
}
