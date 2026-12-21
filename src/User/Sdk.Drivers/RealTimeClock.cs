using DotKernel.Abi;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers
{
    /// <summary>A clock driver's one job (#55): giving Time the wall-clock time it read. Shared by every RTC driver.</summary>
    public static class RealTimeClock
    {
        /// <summary>Sets Time's UTC to <paramref name="unixNanoseconds"/> through the device's Time capability, and logs it.</summary>
        public static Status SetUtc(DeviceContext device, string driver, ulong unixNanoseconds)
        {
            var status = device.Time(out var time);
            if (status == Status.Ok)
                status = time.SetUtc(unixNanoseconds);
            Debug.Print(driver + ": " + (status == Status.Ok ? "set UTC to " + (unixNanoseconds / 1_000_000_000UL).ToString() + " s" : "could not set UTC: " + ((ulong)status).ToString()));
            return status;
        }
    }
}
