using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.GoldfishRtc
{
    /// <summary>
    /// QEMU's Goldfish real-time clock (#55; the Android emulator's goldfish RTC, as Linux's rtc-goldfish reads it):
    /// nanoseconds since 1970-01-01 UTC, read low word first, which latches the high word. Sets Time's UTC from it.
    /// </summary>
    [Driver("goldfish-rtc", Version = "0.1.0")]
    [MatchDeviceTree("google,goldfish-rtc")]
    [BootStart]
    [Requires(DriverResources.Mmio)]
    [Feeds(DriverFeeds.Time)]
    internal sealed class GoldfishRtcDriver : IDriver
    {
        private const ulong TimeLow = 0x00;
        private const ulong TimeHigh = 0x04;

        private static int Main() => DriverHost.Run(new GoldfishRtcDriver());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            var status = device.MapRegisters(0, out var registers);
            if (status != Status.Ok)
                return status;
            ulong low = registers.Read32(TimeLow);
            ulong high = registers.Read32(TimeHigh);
            return RealTimeClock.SetUtc(device, "goldfish-rtc", high << 32 | low);
        }

        public Status RemoveDevice(DeviceContext device, bool surprise) => Status.Ok;

        public Status Stop() => Status.Ok;

        public Status Suspend() => Status.Ok;
    }
}
