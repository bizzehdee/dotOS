namespace DotKernel.Hal
{
    internal static class Platform
    {
        // The status the tests treat as success, the same as x64's isa-debug-exit gives.
        private const uint EmulatorExitSuccess = 33;

        public static void Halt() => Cpu.HaltForever();

        // Ends QEMU through semihosting (QEMU must run with -semihosting), for automated tests.
        public static void ExitEmulator()
        {
            Cpu.SemihostingExit(EmulatorExitSuccess);
            Halt();
        }
    }
}
