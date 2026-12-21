using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.Pl031Rtc
{
    /// <summary>
    /// Arm's PL031 real-time clock (#55; PrimeCell RTC (PL031) Technical Reference Manual): its data register counts
    /// seconds, which QEMU and firmware keep from 1970-01-01 UTC. Sets Time's UTC from it.
    /// </summary>
    [Driver("pl031-rtc", Version = "0.1.0")]
    [MatchDeviceTree("arm,pl031")]
    [BootStart]
    [Requires(DriverResources.Mmio)]
    [Feeds(DriverFeeds.Time)]
    internal sealed class Pl031RtcDriver : IDriver
    {
        private const ulong DataRegister = 0x00;

        private static int Main() => DriverHost.Run(new Pl031RtcDriver());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            var status = device.MapRegisters(0, out var registers);
            if (status != Status.Ok)
                return status;
            ulong seconds = registers.Read32(DataRegister);
            return RealTimeClock.SetUtc(device, "pl031-rtc", seconds * 1_000_000_000UL);
        }

        public Status RemoveDevice(DeviceContext device, bool surprise) => Status.Ok;

        public Status Stop() => Status.Ok;

        public Status Suspend() => Status.Ok;
    }
}
