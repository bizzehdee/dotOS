using DotKernel.Hal.Acpi;
using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.X64
{
    internal sealed unsafe class X64Platform : IHalPlatform
    {
        // QEMU's isa-debug-exit device (-device isa-debug-exit,iobase=0xf4,iosize=0x04) ends QEMU with
        // status (value << 1) | 1: 0x10 gives 33, success, and 0x11 gives 35, failure.
        private const ushort DebugExitPort = 0xF4;
        private const byte DebugExitSuccess = 0x10;
        private const byte DebugExitFailure = 0x11;

        private X64Platform()
        {
        }

        public static void ConsoleInitialise() => Com1Console.Initialise();

        public static void ConsoleWrite(byte value) => Com1Console.Write(value);

        // The console needs no mapping (#29).
        public static void ConsoleUseKernelTables(delegate*<PhysAddr, ulong, VirtAddr> mapDevice)
        {
        }

        // COM1 receive on ISA IRQ 4, wherever the MADT's overrides put it. Needs X64Irq initialised.
        public static bool TryStartSerialReceive(PlatformAccess* platform, out IrqLine line)
        {
            line = X64Irq.IsaLine(Com1Console.IsaIrq);
            Com1Console.EnableReceiveInterrupt();
            return true;
        }

        public static bool TryReadSerial(out byte value) => Com1Console.TryRead(out value);

        public static void ExitEmulator(EmulatorExit status)
        {
            Instructions.OutByte(DebugExitPort, status == EmulatorExit.Success ? DebugExitSuccess : DebugExitFailure);
            X64Cpu.Halt();
        }

        // The FADT's reset register when it has one (q35: port 0xCF9, value 6), then the i8042's reset line.
        public static void Reset(PlatformAccess* platform)
        {
            if (platform != null && platform->HasAcpi && platform->Acpi.TryFind(Fadt.Signature, out var table, out var length)
                && Fadt.TryReadReset(table, length, out var register, out var value))
            {
                if (register.Space == GenericAddress.SpaceSystemIo && register.Address <= ushort.MaxValue)
                    Instructions.OutByte((ushort)register.Address, value);
                else if (register.Space == GenericAddress.SpaceSystemMemory)
                    *(byte*)(platform->DirectMapOffset + register.Address) = value;
            }

            for (var i = 0; i < KeyboardWaitLimit && (Instructions.InByte(KeyboardStatusPort) & KeyboardInputFull) != 0; i++)
            {
            }

            Instructions.OutByte(KeyboardStatusPort, KeyboardPulseReset);
        }

        private const ushort KeyboardStatusPort = 0x64;
        private const byte KeyboardInputFull = 0x02;
        private const byte KeyboardPulseReset = 0xFE;
        private const int KeyboardWaitLimit = 100000;
    }
}
