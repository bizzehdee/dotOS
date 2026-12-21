using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.Uart16550
{
    /// <summary>
    /// A 16550-compatible UART (#55): a PCI serial port's I/O BAR, a PC COM port, or a device tree's MMIO <c>ns16550a</c>.
    /// The kernel keeps the UART it logs to, so this one drives the others. It programs 115200 8N1 where the clock is the
    /// PC's (ports), keeps the firmware's rate where the clock is unknown (MMIO), and serves Console through
    /// <see cref="SerialConsole"/>. Transmit only: Console's input comes from Input.
    /// </summary>
    [Driver("uart16550", Version = "0.1.0")]
    [MatchDeviceTree("ns16550a")]
    [MatchDeviceTree("ns16550")]
    [MatchPciClass(0x07, 0x00, 0x02)]
    [MatchAcpi("PNP0501")]
    [BootStart]
    [Requires(DriverResources.Mmio | DriverResources.IoPorts)]
    [Feeds(DriverFeeds.Console)]
    internal sealed class Uart16550Driver : IDriver
    {
        private const ushort PcDivisor = 1;      // 115200 baud from 1.8432 MHz

        private static int Main() => DriverHost.Run(new Uart16550Driver());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            var status = device.OpenPorts(0, out var registers);
            var ports = status == Status.Ok;
            if (!ports)
                status = device.MapRegisters(0, out registers);
            if (status != Status.Ok)
                return status;
            var port = new Uart16550Port(registers, 0);
            port.Initialise(ports ? PcDivisor : (ushort)0);
            status = SerialConsole.Attach(device, port.Write);
            Debug.Print("uart16550: device " + device.Id + (status == Status.Ok ? " serves Console" : " could not attach to Console: " + ((ulong)status).ToString()));
            return status;
        }

        public Status RemoveDevice(DeviceContext device, bool surprise) => Status.Ok;

        public Status Stop() => Status.Ok;

        public Status Suspend() => Status.Ok;
    }
}
