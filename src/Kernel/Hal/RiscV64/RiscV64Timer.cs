using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.RiscV64
{
    // Placeholder until #21 brings this architecture's clock and timer: none is reported.
    internal sealed unsafe class RiscV64Timer : IHalTimer
    {
        private RiscV64Timer()
        {
        }

        public static bool Initialise(PlatformAccess* platform) => false;

        public static string ClockName => "";

        public static ulong ClockFrequency => 0;

        public static ulong ReadClock() => 0;

        public static string TimerName => "";

        public static ulong TimerFrequency => 0;

        public static string CalibrationSource => "";

        public static string Warning => "";

        public static void ArmOneShot(ulong nanoseconds)
        {
        }

        public static void Disarm()
        {
        }

        // Pushes the compare out of reach, so a pending timer interrupt stops.
        public static void Silence() => Instructions.WriteTimerCompare(0xFFFF_FFFF_FFFF_FFFF);
    }
}
