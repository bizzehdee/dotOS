using DotKernel.Hal.Acpi;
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

        // The identity mapping of the UART lives in TTBR0, which user address spaces take over (#29): the console moves
        // into the kernel's device window, and TTBR0 is left empty.
        public static void ConsoleUseKernelTables(delegate*<PhysAddr, ulong, VirtAddr> mapDevice)
        {
            Pl011Console.Remap((nuint)mapDevice(new PhysAddr(Pl011Console.Pl011Base), 4096).Value);
            Arm64Mmu.LeaveBootTtbr0();
        }

        // The console's PL011 and its GIC interrupt, from the SPCR or the device tree's arm,pl011 node.
        // Only the UART the console already writes to (Pl011Console) is used.
        public static bool TryStartSerialReceive(PlatformAccess* platform, out IrqLine line)
        {
            line = default;
            if (!TryFindConsoleInterrupt(platform, out var intid, out var edge))
                return false;

            line = new IrqLine(intid, edge ? IrqTrigger.Edge : IrqTrigger.Level, IrqPolarity.ActiveHigh);
            Pl011Console.EnableReceiveInterrupt();
            return true;
        }

        public static bool TryReadSerial(out byte value) => Pl011Console.TryRead(out value);

        // Ends QEMU through semihosting (QEMU must run with -semihosting).
        public static void ExitEmulator(EmulatorExit status)
        {
            Instructions.SemihostingExit(status == EmulatorExit.Success ? EmulatorExitSuccess : EmulatorExitFailure);
            Arm64Cpu.Halt();
        }

        // PSCI SYSTEM_RESET (#58; Arm DEN 0022, function 0x8400_0009), through the conduit the device tree's /psci
        // "method" or the FADT's ARM_BOOT_ARCH names. Without PSCI it returns and the caller halts.
        public static void Reset(PlatformAccess* platform) => CallPsci(platform, PsciSystemReset);

        // PSCI SYSTEM_OFF (#79; function 0x8400_0008), as above.
        public static void PowerOff(PlatformAccess* platform, bool hasSleepType, byte typeA, byte typeB) => CallPsci(platform, PsciSystemOff);

        // Nothing to try PSCI's SYSTEM_SUSPEND on: QEMU has none (#109).
        public static SleepResult Sleep(PlatformAccess* platform, byte typeA, byte typeB) => SleepResult.NotPossible;

        private static void CallPsci(PlatformAccess* platform, ulong function)
        {
            var conduit = platform == null ? PsciConduit.None : FindPsci(platform);
            if (conduit == PsciConduit.Hvc)
                Instructions.PsciHvc(function, 0, 0, 0);
            else if (conduit == PsciConduit.Smc)
                Instructions.PsciSmc(function, 0, 0, 0);
        }

        /// <summary>How PSCI is called on this machine.</summary>
        internal static PsciConduit FindPsci(PlatformAccess* platform)
        {
            if (platform->HasDeviceTree && platform->DeviceTree.TryFindTopLevelNode("psci", out var psci)
                && platform->DeviceTree.TryGetProperty(psci, "method", out var method, out var length) && length >= 3)
                return method[0] == (byte)'h' ? PsciConduit.Hvc : method[0] == (byte)'s' ? PsciConduit.Smc : PsciConduit.None;
            if (platform->HasAcpi && platform->Acpi.TryFind(Fadt.Signature, out var table, out var tableLength)
                && Fadt.TryReadArmBootFlags(table, tableLength, out var flags) && (flags & Fadt.ArmPsciCompliant) != 0)
                return (flags & Fadt.ArmPsciUseHvc) != 0 ? PsciConduit.Hvc : PsciConduit.Smc;
            return PsciConduit.None;
        }

        private const ulong PsciSystemOff = 0x8400_0008;
        private const ulong PsciSystemReset = 0x8400_0009;

        internal enum PsciConduit
        {
            None,
            Hvc,
            Smc,
        }

        private static bool TryFindConsoleInterrupt(PlatformAccess* platform, out uint intid, out bool edge)
        {
            intid = 0;
            edge = false;
            if (platform->HasAcpi)
            {
                return platform->Acpi.TryFind(Spcr.Signature, out var table, out var length)
                    && Spcr.TryRead(table, length, out var type, out var registers, out var gic, out intid)
                    && type == Spcr.InterfacePl011 && gic && registers.Address == Pl011Console.Pl011Base;
            }

            // <type number flags>: type 0 is an SPI, numbered from INTID 32; flags 1 and 2 are edges.
            var tree = platform->DeviceTree;
            if (!platform->HasDeviceTree
                || !tree.TryFindCompatible("arm,pl011", out var uart, out var addressCells, out var sizeCells)
                || !tree.TryReadReg(uart, 0, addressCells, sizeCells, out var address, out _)
                || address != Pl011Console.Pl011Base
                || !tree.TryReadCell(uart, "interrupts", 0, out var specifierType) || specifierType != 0
                || !tree.TryReadCell(uart, "interrupts", 1, out var number)
                || !tree.TryReadCell(uart, "interrupts", 2, out var flags))
                return false;

            intid = number + 32;
            edge = (flags & 0b0011) != 0;
            return true;
        }
    }
}
