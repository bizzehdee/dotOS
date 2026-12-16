using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.X64
{
    internal sealed class X64Platform : IHalPlatform
    {
        // QEMU's isa-debug-exit device (-device isa-debug-exit,iobase=0xf4,iosize=0x04) ends QEMU with
        // status (value << 1) | 1, so 0x10 gives 33: the status the tests treat as success.
        private const ushort DebugExitPort = 0xF4;
        private const byte DebugExitSuccess = 0x10;

        private X64Platform()
        {
        }

        public static void ConsoleInitialise() => Com1Console.Initialise();

        public static void ConsoleWrite(byte value) => Com1Console.Write(value);

        public static void ExitEmulator()
        {
            Instructions.OutByte(DebugExitPort, DebugExitSuccess);
            X64Cpu.Halt();
        }
    }
}
