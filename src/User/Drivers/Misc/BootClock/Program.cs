using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.User.Runtime;

namespace DotOS.Drivers.BootClock
{
    /// <summary>
    /// The date at boot (#55). Device makes a <c>bus:boot-clock</c> node from the kernel's copy of Limine's date at boot;
    /// this driver adds the monotonic time since then and sets Time's UTC. It is the only wall clock on arm64 under UEFI,
    /// where the firmware disables the PL031's device-tree node to keep it for its own runtime service. It only seeds UTC
    /// (#142): an RTC driver's reading wins, since some firmware (edk2 on riscv64) has no clock and reports a fixed date.
    /// </summary>
    [Driver("boot-clock", Version = "0.1.0")]
    [MatchBus("boot-clock")]
    [BootStart]
    [Feeds(DriverFeeds.Time)]
    internal sealed class BootClockDriver : IDriver, IResumableDriver
    {
        private static int Main() => DriverHost.Run(new BootClockDriver());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            var status = device.Firmware(out var description);
            if (status != Status.Ok)
                return status;
            if (!BootDate.TryUtcNow(description, Clock.MonotonicNanoseconds, out var utc))
            {
                Debug.Print("the date at boot was not valid");
                return Status.InvalidArgument;
            }

            return RealTimeClock.SeedUtc(device, utc);
        }

        public Status RemoveDevice(DeviceContext device, bool surprise) => Status.Ok;

        public Status Stop() => Status.Ok;

        public Status Suspend() => Status.Ok;

        // The date was that of the start; since then the system's own clock counts.
        public Status Resume() => Status.Ok;
    }
}
