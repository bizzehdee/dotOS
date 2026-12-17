using DotKernel.Hal.Time;

namespace DotKernel.Core.Time
{
    // The kernel's monotonic time, from the HAL's clock. Valid once InterruptStartup has found a clock.
    internal static class Clock
    {
        public static ulong Nanoseconds => TimeConversion.ToNanoseconds(HalTimer.ReadClock(), HalTimer.ClockFrequency);
    }
}
