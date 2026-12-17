using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.Arm64
{
    internal sealed unsafe class Arm64Platform : IHalPlatform
    {
        // The statuses the tests read, the same as x64's isa-debug-exit gives.
        private const uint EmulatorExitSuccess = 33;
        private const uint EmulatorExitFailure = 35;

        private Arm64Platform()
        {
        }

        // The firmware has already set the PL011 up; there is nothing to do.
        public static void ConsoleInitialise()
        {
        }

        public static void ConsoleWrite(byte value) => Pl011Console.Write(value);

        // Ends QEMU through semihosting (QEMU must run with -semihosting).
        // Until #20.
        public static bool TryStartSerialReceive(PlatformAccess* platform, out IrqLine line)
        {
            line = default;
            return false;
        }

        public static bool TryReadSerial(out byte value)
        {
            value = 0;
            return false;
        }

        public static void ExitEmulator(EmulatorExit status)
        {
            Instructions.SemihostingExit(status == EmulatorExit.Success ? EmulatorExitSuccess : EmulatorExitFailure);
            Arm64Cpu.Halt();
        }
    }
}
