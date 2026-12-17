using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.RiscV64
{
    internal sealed unsafe class RiscV64Platform : IHalPlatform
    {
        // The statuses the tests read, the same as x64's isa-debug-exit and arm64's semihosting give.
        private const uint EmulatorExitSuccess = 33;
        private const uint EmulatorExitFailure = 35;

        private static bool s_debugConsole;

        private RiscV64Platform()
        {
        }

        // The SBI debug console needs no MMIO mapping, so it works before the kernel owns its page
        // tables. Firmware older than SBI 2.0 lacks it; the legacy putchar serves then.
        public static void ConsoleInitialise() => s_debugConsole = Sbi.ProbeExtension(Sbi.ExtensionDebugConsole);

        public static void ConsoleWrite(byte value)
        {
            if (s_debugConsole)
                Sbi.DebugConsoleWrite(value);
            else
                Sbi.LegacyConsolePutchar(value);
        }

        // Ends QEMU through semihosting (QEMU must run with -semihosting), as on arm64.
        // Until #21.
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
            RiscV64Cpu.Halt();
        }
    }
}
