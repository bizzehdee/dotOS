using DotKernel.Hal.Acpi;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Time;

namespace DotKernel.Hal.X64
{
    // x64 time (plan §17.1, M4 decisions in §21). The LAPIC timer, divided by 16, is the one-shot timer;
    // it and the TSC are calibrated together over one 20 ms window against the first reference present:
    // the HPET, then the ACPI PM timer, then the PIT. The clock is the TSC when CPUID reports it
    // invariant, otherwise a 64-bit HPET, otherwise the TSC with a warning.
    internal sealed unsafe class X64Timer : IHalTimer
    {
        private const ulong CalibrationNanoseconds = 20_000_000;
        private const uint DivideBy16 = 0b0011;
        private const uint MaximumCount = 0xFFFF_FFFF;
        private const uint CpuidLeafExtendedMax = 0x8000_0000;
        private const uint CpuidLeafPowerManagement = 0x8000_0007;
        private const uint CpuidInvariantTsc = 1u << 8;     // CPUID.80000007H:EDX[8]
        private const ulong PmTimerMmioBytes = 4;

        private static ulong s_tscFrequency;
        private static ulong s_lapicFrequency;
        private static bool s_clockIsHpet;
        private static string s_calibration = "";
        private static string s_warning = "";

        private X64Timer()
        {
        }

        private static ulong s_clockOffset;

        public static string ClockName => s_clockIsHpet ? "HPET" : "TSC";

        public static ulong ClockFrequency => s_clockIsHpet ? Hpet.Frequency : s_tscFrequency;

        public static ulong ReadClock() => ReadCounter() + s_clockOffset;

        /// <summary>After a sleep (#109), in which the counters may have begun anew: the clock goes on from <paramref name="clock"/>.</summary>
        public static void Restore(ulong clock)
        {
            if (Hpet.IsStarted)
                Hpet.Restart();
            InitialiseCpu();
            s_clockOffset = clock - ReadCounter();
        }

        private static ulong ReadCounter() => s_clockIsHpet ? Hpet.Read() : Instructions.ReadTimeStampCounter();

        public static string TimerName => "LAPIC";

        public static ulong TimerFrequency => s_lapicFrequency;

        public static string CalibrationSource => s_calibration;

        public static string Warning => s_warning;

        public static bool Initialise(PlatformAccess* platform)
        {
            var hasHpet = TryStartHpet(platform);
            var hasPmTimer = !hasHpet && TryFindPmTimer(platform);

            LocalApic.Write(LocalApic.RegisterDivideConfiguration, DivideBy16);
            LocalApic.Write(LocalApic.RegisterLvtTimer, LocalApic.LvtMasked | X64Vectors.LocalTimer);
            LocalApic.Write(LocalApic.RegisterInitialCount, MaximumCount);

            ulong lapicDelta, tscDelta, referenceDelta, referenceFrequency;
            if (hasHpet || hasPmTimer)
            {
                referenceFrequency = hasHpet ? Hpet.Frequency : TimerCalibration.PmTimerFrequency;
                var bits = hasHpet ? (Hpet.Is64Bit ? 64 : 32) : PmTimer.Bits;
                var window = TimeConversion.ToCounts(CalibrationNanoseconds, referenceFrequency);
                var lapicStart = LocalApic.Read(LocalApic.RegisterCurrentCount);
                var tscStart = Instructions.ReadTimeStampCounter();
                var referenceStart = ReadReference(hasHpet);
                do
                {
                    referenceDelta = TimerCalibration.Delta(referenceStart, ReadReference(hasHpet), bits);
                }
                while (referenceDelta < window);

                tscDelta = Instructions.ReadTimeStampCounter() - tscStart;
                lapicDelta = lapicStart - LocalApic.Read(LocalApic.RegisterCurrentCount);
                s_calibration = hasHpet ? "HPET" : "PM timer";
            }
            else
            {
                var count = TimerCalibration.PitCount(CalibrationNanoseconds);
                Pit.Load(count);
                var lapicStart = LocalApic.Read(LocalApic.RegisterCurrentCount);
                var tscStart = Instructions.ReadTimeStampCounter();
                Pit.Go();
                while (!Pit.Expired)
                {
                }

                tscDelta = Instructions.ReadTimeStampCounter() - tscStart;
                lapicDelta = lapicStart - LocalApic.Read(LocalApic.RegisterCurrentCount);
                referenceDelta = count;
                referenceFrequency = TimerCalibration.PitFrequency;
                s_calibration = "PIT";
            }

            LocalApic.Write(LocalApic.RegisterInitialCount, 0);
            s_lapicFrequency = TimerCalibration.Frequency(lapicDelta, referenceDelta, referenceFrequency);
            s_tscFrequency = TimerCalibration.Frequency(tscDelta, referenceDelta, referenceFrequency);
            if (s_lapicFrequency == 0 || s_tscFrequency == 0)
                return false;

            if (!HasInvariantTsc())
            {
                s_clockIsHpet = hasHpet && Hpet.Is64Bit;
                if (!s_clockIsHpet)
                    s_warning = "clock: TSC is not invariant";
            }

            return true;
        }

        // Another CPU (#24): the same divider, the timer masked until armed. Every LAPIC timer runs at the
        // bus or crystal clock, so the boot CPU's calibration holds.
        public static void InitialiseCpu()
        {
            LocalApic.Write(LocalApic.RegisterDivideConfiguration, DivideBy16);
            LocalApic.Write(LocalApic.RegisterInitialCount, 0);
            LocalApic.Write(LocalApic.RegisterLvtTimer, LocalApic.LvtMasked | X64Vectors.LocalTimer);
        }

        public static void ArmOneShot(ulong nanoseconds)
        {
            var counts = TimeConversion.ToCounts(nanoseconds, s_lapicFrequency);
            var initial = counts == 0 ? 1u : counts > MaximumCount ? MaximumCount : (uint)counts;
            LocalApic.Write(LocalApic.RegisterLvtTimer, X64Vectors.LocalTimer);      // one-shot, unmasked
            LocalApic.Write(LocalApic.RegisterInitialCount, initial);
        }

        public static void Disarm()
        {
            LocalApic.Write(LocalApic.RegisterInitialCount, 0);
            LocalApic.Write(LocalApic.RegisterLvtTimer, LocalApic.LvtMasked | X64Vectors.LocalTimer);
        }

        private static ulong ReadReference(bool hpet) => hpet ? Hpet.Read() : PmTimer.Read();

        private static bool TryStartHpet(PlatformAccess* platform)
        {
            if (!platform->HasAcpi || !platform->Acpi.TryFind(HpetTable.Signature, out var table, out var length)
                || !HpetTable.TryReadBase(table, length, out var address))
                return false;

            return Hpet.Start(platform->MapDevice(new PhysAddr(address), Hpet.MmioBytes).Value);
        }

        private static bool TryFindPmTimer(PlatformAccess* platform)
        {
            if (!platform->HasAcpi || !platform->Acpi.TryFind(Fadt.Signature, out var table, out var length)
                || !Fadt.TryReadPmTimer(table, length, out var block))
                return false;

            var mmio = block.IsPort ? 0 : platform->MapDevice(new PhysAddr(block.Address), PmTimerMmioBytes).Value;
            PmTimer.Use(block, mmio);
            return true;
        }

        private static bool HasInvariantTsc()
        {
            CpuidResult result;
            Instructions.Cpuid(CpuidLeafExtendedMax, 0, &result);
            if (result.Eax < CpuidLeafPowerManagement)
                return false;
            Instructions.Cpuid(CpuidLeafPowerManagement, 0, &result);
            return (result.Edx & CpuidInvariantTsc) != 0;
        }
    }
}
