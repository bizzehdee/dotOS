using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Uart16550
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
    internal sealed class Uart16550Driver : IDriver, IResumableDriver
    {
        private const ushort PcDivisor = 1;      // 115200 baud from 1.8432 MHz

        private readonly System.Collections.Generic.List<Attached> _ports = new System.Collections.Generic.List<Attached>();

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
            var attached = new Attached(device, port, ports ? PcDivisor : (ushort)0);
            attached.Initialise();
            status = SerialConsole.Attach(device, port.Write);
            if (status == Status.Ok)
                _ports.Add(attached);
            Debug.Print("device " + device.Id + (status == Status.Ok ? " serves Console" : " could not attach to Console: " + ((ulong)status).ToString()));
            return status;
        }

        public Status RemoveDevice(DeviceContext device, bool surprise)
        {
            for (var i = _ports.Count - 1; i >= 0; i--)
            {
                if (_ports[i].Device == device)
                    _ports.RemoveAt(i);
            }

            return Status.Ok;
        }

        public Status Stop() => Status.Ok;

        public Status Suspend() => Status.Ok;

        public Status Resume()
        {
            foreach (var port in _ports)
                port.Initialise();
            return Status.Ok;
        }

        private sealed class Attached
        {
            private readonly Uart16550Port _port;
            private readonly ushort _divisor;

            public Attached(DeviceContext device, Uart16550Port port, ushort divisor)
            {
                Device = device;
                _port = port;
                _divisor = divisor;
            }

            public DeviceContext Device { get; }

            public void Initialise() => _port.Initialise(_divisor);
        }
    }
}
