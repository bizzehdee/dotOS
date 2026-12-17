using DotKernel.Hal.Contracts;
using DotKernel.Hal.Time;

namespace DotKernel.Hal.RiscV64
{
    // riscv64 time (plan §3.2, §17.3): the clock is the time CSR at /cpus timebase-frequency; the one-shot
    // is Sstc's stimecmp when the hart reports Sstc, otherwise the SBI timer extension. Both raise the
    // supervisor timer interrupt, which stays pending until the compare moves past the count.
    internal sealed unsafe class RiscV64Timer : IHalTimer
    {
        private const ulong SieTimer = 1UL << 5;
        private const ulong Never = 0xFFFF_FFFF_FFFF_FFFF;

        private static ulong s_frequency;
        private static bool s_sstc;

        private RiscV64Timer()
        {
        }

        public static string ClockName => "time";

        public static ulong ClockFrequency => s_frequency;

        public static ulong ReadClock() => Instructions.ReadTime();

        public static string TimerName => s_sstc ? "Sstc" : "SBI";

        public static ulong TimerFrequency => s_frequency;

        public static string CalibrationSource => "";

        public static string Warning => "";

        public static bool Initialise(PlatformAccess* platform)
        {
            if (!platform->HasDeviceTree
                || !platform->DeviceTree.TryFindTopLevelNode("cpus", out var cpus)
                || !platform->DeviceTree.TryReadCell(cpus, "timebase-frequency", 0, out var frequency)
                || frequency == 0)
                return false;

            s_frequency = frequency;
            s_sstc = RiscV64Cpu.Has(RiscVExtension.Sstc);
            if (!s_sstc && !Sbi.ProbeExtension(Sbi.ExtensionTimer))
                return false;

            Silence();
            Instructions.SetInterruptEnable(SieTimer);
            return true;
        }

        public static void ArmOneShot(ulong nanoseconds)
        {
            var counts = TimeConversion.ToCounts(nanoseconds, s_frequency);
            SetCompare(Instructions.ReadTime() + (counts == 0 ? 1 : counts));
        }

        public static void Disarm() => Silence();

        // Pushes the compare out of reach, so a pending timer interrupt stops.
        public static void Silence() => SetCompare(Never);

        // Another hart (#24): its own compare, out of reach, and its timer interrupt enabled.
        public static void InitialiseCpu()
        {
            Silence();
            Instructions.SetInterruptEnable(SieTimer);
        }

        private static void SetCompare(ulong time)
        {
            if (s_sstc)
                Instructions.WriteTimerCompare(time);
            else
                Sbi.SetTimer(time);
        }
    }
}
