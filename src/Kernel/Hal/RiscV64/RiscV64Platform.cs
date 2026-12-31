using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;

namespace DotKernel.Hal.RiscV64
{
    internal sealed unsafe class RiscV64Platform : IHalPlatform
    {
        // The statuses the tests read, the same as x64's isa-debug-exit and arm64's semihosting give.
        private const uint EmulatorExitSuccess = 33;
        private const uint EmulatorExitFailure = 35;

        private const uint EdgeFlags = 0b0011;
        private const uint FallingEdgeFlag = 0b0010;
        private const uint LevelHighFlags = 0b0100;
        private const uint LevelLowFlag = 0b1000;

        private static bool s_debugConsole;

        private RiscV64Platform()
        {
        }

        // The SBI debug console needs no MMIO mapping, so it works before the kernel owns its page
        // tables. Firmware older than SBI 2.0 lacks it; the legacy putchar serves then.
        public static void ConsoleInitialise(Requests* requests) => s_debugConsole = Sbi.ProbeExtension(Sbi.ExtensionDebugConsole);

        // The console needs no mapping (#29).
        public static void ConsoleUseKernelTables(delegate*<PhysAddr, ulong, VirtAddr> mapDevice)
        {
        }

        public static void ConsoleWrite(byte value)
        {
            if (s_debugConsole)
                Sbi.DebugConsoleWrite(value);
            else
                Sbi.LegacyConsolePutchar(value);
        }

        // The NS16550A whose interrupt-parent is the controller RiscV64Irq chose. Its specifier is the
        // source, then, with two cells (APLIC), flags: 1 and 2 are edges, 8 is level low. With one cell
        // (PLIC) it is level high, which is what the UART drives.
        public static bool TryStartSerialReceive(PlatformAccess* platform, out IrqLine line)
        {
            line = default;
            if (!platform->HasDeviceTree)
                return false;

            var tree = platform->DeviceTree;
            for (var i = 0; tree.TryFindCompatible("ns16550a", i, out var uart, out var addressCells, out var sizeCells); i++)
            {
                if (!tree.TryReadCell(uart, "interrupt-parent", 0, out var parent) || parent != RiscV64Irq.ControllerPhandle
                    || !tree.TryReadCell(uart, "interrupts", 0, out var source)
                    || !tree.TryReadReg(uart, 0, addressCells, sizeCells, out var address, out var size))
                    continue;

                uint flags = LevelHighFlags;
                if (RiscV64Irq.SpecifierCells >= 2 && !tree.TryReadCell(uart, "interrupts", 1, out flags))
                    continue;
                var shift = tree.TryReadCell(uart, "reg-shift", 0, out var regShift) ? (int)regShift : 0;

                line = new IrqLine(
                    source,
                    (flags & EdgeFlags) != 0 ? IrqTrigger.Edge : IrqTrigger.Level,
                    (flags & (FallingEdgeFlag | LevelLowFlag)) != 0 ? IrqPolarity.ActiveLow : IrqPolarity.ActiveHigh);
                Ns16550.EnableReceiveInterrupt(platform->MapDevice(new PhysAddr(address), size).Value, shift);
                return true;
            }

            return false;
        }

        public static bool TryReadSerial(out byte value) => Ns16550.TryRead(out value);

        // Ends QEMU through semihosting (QEMU must run with -semihosting), as on arm64.
        public static void ExitEmulator(EmulatorExit status)
        {
            Instructions.SemihostingExit(status == EmulatorExit.Success ? EmulatorExitSuccess : EmulatorExitFailure);
            RiscV64Cpu.Halt();
        }

        // SBI System Reset (#58; SBI spec, "System Reset Extension": EID "SRST", function 0, a cold reboot for no stated
        // reason). Returns only when the firmware has no such extension, and the caller halts.
        public static void Reset(PlatformAccess* platform) => CallSystemReset(SbiColdReboot);

        // The same call with the type for turning off (#79).
        public static void PowerOff(PlatformAccess* platform, bool hasSleepType, byte typeA, byte typeB) => CallSystemReset(SbiShutdown);

        // Nothing to try SBI's system suspend on: QEMU has none (#109).
        public static SleepResult Sleep(PlatformAccess* platform, byte typeA, byte typeB) => SleepResult.NotPossible;

        private static void CallSystemReset(ulong type)
        {
            ulong result = 0;
            Instructions.SbiCall(SbiSystemReset, 0, type, SbiNoReason, &result);
        }

        private const ulong SbiSystemReset = 0x5352_5354;
        private const ulong SbiShutdown = 0;
        private const ulong SbiColdReboot = 1;
        private const ulong SbiNoReason = 0;
    }
}
