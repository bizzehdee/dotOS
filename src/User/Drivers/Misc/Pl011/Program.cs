using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.Pl011
{
    /// <summary>
    /// Arm's PL011 UART (#55), from a device tree's <c>arm,pl011</c> or ACPI's <c>ARMH0011</c>. The kernel keeps the PL011
    /// it logs to; this drives any other and serves Console through <see cref="SerialConsole"/>. Transmit only.
    /// </summary>
    [Driver("pl011", Version = "0.1.0")]
    [MatchDeviceTree("arm,pl011")]
    [MatchAcpi("ARMH0011")]
    [BootStart]
    [Requires(DriverResources.Mmio)]
    [Feeds(DriverFeeds.Console)]
    internal sealed class Pl011Driver : IDriver
    {
        private static int Main() => DriverHost.Run(new Pl011Driver());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            var status = device.MapRegisters(0, out var registers);
            if (status != Status.Ok)
                return status;
            var port = new Pl011Port(registers);
            port.Initialise();
            status = SerialConsole.Attach(device, port.Write);
            Debug.Print("pl011: device " + device.Id + (status == Status.Ok ? " serves Console" : " could not attach to Console: " + ((ulong)status).ToString()));
            return status;
        }

        public Status RemoveDevice(DeviceContext device, bool surprise) => Status.Ok;

        public Status Stop() => Status.Ok;

        public Status Suspend() => Status.Ok;
    }
}
