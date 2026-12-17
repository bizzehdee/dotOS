using DotKernel.Hal.Acpi;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Time;

namespace DotKernel.Hal.Arm64
{
    // The arm64 generic timer (plan §3.2): CNTVCT_EL0 at CNTFRQ_EL0 is the clock, and the virtual timer
    // (CNTV_CVAL_EL0/CNTV_CTL_EL0) the one-shot. Under VHE at EL2 the same names reach the EL2 virtual
    // timer, whose PPI differs, so the INTID follows the exception level: from the GTDT or the device
    // tree's arm,armv8-timer node, else the BSA's recommended 27 (EL1) or 28 (EL2).
    internal sealed unsafe class Arm64Timer : IHalTimer
    {
        private const uint BsaEl1VirtualTimer = 27;
        private const uint BsaEl2VirtualTimer = 28;
        private const uint FirstPpi = 16;
        private const ulong ControlEnable = 1;
        private const int TimerEntryVirtual = 2;        // arm,armv8-timer interrupts: sec-phys, phys, virt, hyp-phys, hyp-virt
        private const int TimerEntryHypervisorVirtual = 4;
        private const uint SpecifierTypePpi = 1;
        private const uint SpecifierEdgeFlags = 0b0011;  // rising or falling edge; 4 and 8 are levels

        private static ulong s_frequency;

        private Arm64Timer()
        {
        }

        public static string ClockName => "CNTVCT";

        public static ulong ClockFrequency => s_frequency;

        public static ulong ReadClock() => Instructions.ReadVirtualCounter();

        public static string TimerName => "CNTV";

        public static ulong TimerFrequency => s_frequency;

        public static string CalibrationSource => "";

        public static string Warning => "";

        public static bool Initialise(PlatformAccess* platform)
        {
            s_frequency = Instructions.ReadCounterFrequency() & 0xFFFF_FFFF;
            if (s_frequency == 0)
                return false;

            var el2 = Instructions.ReadCurrentExceptionLevel() == 2;
            if (!TryFindInterrupt(platform, el2, out var intid, out var edge))
            {
                intid = el2 ? BsaEl2VirtualTimer : BsaEl1VirtualTimer;
                edge = false;
            }

            Silence();
            Arm64Irq.EnableTimer(intid, edge);
            return true;
        }

        // Another CPU (#24): its own virtual timer, off, and its own copy of the timer's PPI enabled.
        public static void InitialiseCpu()
        {
            Silence();
            Arm64Irq.EnableTimerOnThisCpu();
        }

        public static void ArmOneShot(ulong nanoseconds)
        {
            var counts = TimeConversion.ToCounts(nanoseconds, s_frequency);
            Instructions.WriteVirtualTimerCompare(Instructions.ReadVirtualCounter() + (counts == 0 ? 1 : counts));
            Instructions.WriteVirtualTimerControl(ControlEnable);
        }

        public static void Disarm() => Silence();

        // Disables the virtual timer, so its level-triggered interrupt stops.
        public static void Silence() => Instructions.WriteVirtualTimerControl(0);

        private static bool TryFindInterrupt(PlatformAccess* platform, bool el2, out uint intid, out bool edge)
        {
            intid = 0;
            edge = false;
            if (platform->HasAcpi)
            {
                return platform->Acpi.TryFind(Gtdt.Signature, out var table, out var length)
                    && Gtdt.TryReadVirtualTimer(table, length, el2, out intid, out edge);
            }

            if (!platform->HasDeviceTree)
                return false;

            // A GIC specifier is <type number flags>, or four cells with PPI partitions.
            var tree = platform->DeviceTree;
            var cells = 3;
            if ((tree.TryFindCompatible("arm,gic-v3", out var gic, out _, out _)
                    || tree.TryFindCompatible("arm,cortex-a15-gic", out gic, out _, out _)
                    || tree.TryFindCompatible("arm,gic-400", out gic, out _, out _))
                && tree.TryReadCell(gic, "#interrupt-cells", 0, out var gicCells))
                cells = (int)gicCells;

            var entry = el2 ? TimerEntryHypervisorVirtual : TimerEntryVirtual;
            if (!tree.TryFindCompatible("arm,armv8-timer", out var timer, out _, out _)
                || !tree.TryReadCell(timer, "interrupts", entry * cells, out var type)
                || !tree.TryReadCell(timer, "interrupts", entry * cells + 1, out var number)
                || !tree.TryReadCell(timer, "interrupts", entry * cells + 2, out var flags)
                || type != SpecifierTypePpi)
                return false;

            intid = number + FirstPpi;
            edge = (flags & SpecifierEdgeFlags) != 0;
            return true;
        }
    }
}
