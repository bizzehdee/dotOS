using DotKernel.Hal.Limine;

namespace DotKernel.Hal.Contracts
{
    /// <summary>The machine around the CPU: early console and emulator control (plan §3.1).</summary>
    internal unsafe interface IHalPlatform
    {
        /// <summary>Prepares the early serial console, which the boot loader's answers may say the place of. Called once, before any <see cref="ConsoleWrite"/>.</summary>
        static abstract void ConsoleInitialise(Requests* requests);

        /// <summary>
        /// Once the kernel's own tables are active: moves the console onto a mapping they hold, through
        /// <paramref name="mapDevice"/>, where it still used a boot-time mapping user address spaces take over (arm64's
        /// TTBR0 identity mapping of the PL011, #29). A no-op elsewhere.
        /// </summary>
        static abstract void ConsoleUseKernelTables(delegate*<PhysAddr, ulong, VirtAddr> mapDevice);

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

        /// <summary>
        /// Restarts the machine (#58) the platform's way, from the firmware tables in <paramref name="platform"/>; returns only
        /// when it could not, and the caller halts. Under QEMU with <c>-no-reboot</c> the reset ends the run.
        /// </summary>
        static abstract void Reset(PlatformAccess* platform);

        /// <summary>
        /// Turns the machine off (#79); returns only when it could not. x86 needs what the firmware's <c>\_S5</c> gives for its two registers; the
        /// others take no notice of it.
        /// </summary>
        static abstract void PowerOff(PlatformAccess* platform, bool hasSleepType, byte typeA, byte typeB);

        /// <summary>
        /// Suspends the machine to memory (#109), with what the firmware's <c>\_S3</c> gives, and returns once it is awake. On the boot CPU while no other
        /// is online, interrupts masked. The timer is not armed after it.
        /// </summary>
        static abstract SleepResult Sleep(PlatformAccess* platform, byte typeA, byte typeB);
    }
}
