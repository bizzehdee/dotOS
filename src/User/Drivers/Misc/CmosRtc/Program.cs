using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.CmosRtc
{
    /// <summary>The PC's CMOS real-time clock (#55), reported by acpi-platform as PNP0B00: sets Time's UTC from it.</summary>
    [Driver("cmos-rtc", Version = "0.1.0")]
    [MatchAcpi("PNP0B00")]
    [BootStart]
    [Requires(DriverResources.IoPorts)]
    [Feeds(DriverFeeds.Time)]
    internal sealed class CmosRtcDriver : IDriver
    {
        private static int Main() => DriverHost.Run(new CmosRtcDriver());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            var status = device.OpenPorts(0, out var ports);
            if (status != Status.Ok)
                return status;
            if (!new CmosClock(ports).TryRead(out var seconds))
            {
                Debug.Print("cmos-rtc: the clock never gave a valid time");
                return Status.NotFound;
            }

            return RealTimeClock.SetUtc(device, "cmos-rtc", seconds * 1_000_000_000UL);
        }

        public Status RemoveDevice(DeviceContext device, bool surprise) => Status.Ok;

        public Status Stop() => Status.Ok;

        public Status Suspend() => Status.Ok;
    }
}
