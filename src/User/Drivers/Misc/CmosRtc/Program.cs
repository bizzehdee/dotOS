using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.User.Runtime;

namespace DotOS.Drivers.CmosRtc
{
    /// <summary>The PC's CMOS real-time clock (#55), reported by the ACPI subsystem as PNP0B00: sets Time's UTC from it.</summary>
    [Driver("cmos-rtc", Version = "0.1.0")]
    [MatchAcpi("PNP0B00")]
    [Requires(DriverResources.IoPorts)]
    [Feeds(DriverFeeds.Time)]
    internal sealed class CmosRtcDriver : IDriver, IResumableDriver
    {
        private DeviceContext _device;
        private CmosClock _clock;

        private static int Main() => DriverHost.Run(new CmosRtcDriver());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            var status = device.OpenPorts(0, out var ports);
            if (status != Status.Ok)
                return status;
            _clock = new CmosClock(ports);
            _device = device;
            return Resume();
        }

        /// <summary>It ran on while the machine slept, and the system's clock did not (#109).</summary>
        public Status Resume()
        {
            if (_clock == null)
                return Status.Ok;
            if (!_clock.TryRead(out var seconds))
            {
                Debug.Print("the clock never gave a valid time");
                return Status.NotFound;
            }

            return RealTimeClock.SetUtc(_device, seconds * 1_000_000_000UL);
        }

        public Status RemoveDevice(DeviceContext device, bool surprise)
        {
            _clock = null;
            return Status.Ok;
        }

        public Status Stop() => Status.Ok;

        public Status Suspend() => Status.Ok;
    }
}
