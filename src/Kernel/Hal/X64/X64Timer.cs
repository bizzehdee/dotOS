using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.X64
{
    // Placeholder until #19 brings this architecture's clock and timer: none is reported.
    internal sealed unsafe class X64Timer : IHalTimer
    {
        private X64Timer()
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
    }
}
