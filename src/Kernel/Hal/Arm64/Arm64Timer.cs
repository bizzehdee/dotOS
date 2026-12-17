using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.Arm64
{
    // Placeholder until #20 brings this architecture's clock and timer: none is reported.
    internal sealed unsafe class Arm64Timer : IHalTimer
    {
        private Arm64Timer()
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

        // Disables the virtual timer, so its level-triggered interrupt stops.
        public static void Silence() => Instructions.WriteVirtualTimerControl(0);
    }
}
