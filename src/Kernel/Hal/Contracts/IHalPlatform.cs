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
        /// Ends QEMU with exit status 33, the status the integration tests treat as success, then halts.
        /// On hardware without QEMU's test device it only halts.
        /// </summary>
        static abstract void ExitEmulator();
    }
}
