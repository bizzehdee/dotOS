namespace DotKernel.Hal
{
    internal static class Platform
    {
        // QEMU's isa-debug-exit device (-device isa-debug-exit,iobase=0xf4,iosize=0x04) ends QEMU with
        // status (value << 1) | 1, so 0x10 gives 33: the status the tests treat as success.
        private const ushort DebugExitPort = 0xF4;
        private const byte DebugExitSuccess = 0x10;

        public static void Halt() => Cpu.HaltForever();

        // Ends the emulator, for automated tests. On real hardware the write does nothing and the CPU
        // halts.
        public static void ExitEmulator()
        {
            Cpu.OutByte(DebugExitPort, DebugExitSuccess);
            Halt();
        }
    }
}
