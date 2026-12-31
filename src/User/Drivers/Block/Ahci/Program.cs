using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Block.Ahci
{
    /// <summary>AHCI controllers (#70); each ATA disk on one of their ports is published as an <see cref="IBlockDevice"/>.</summary>
    [Driver("ahci", Version = "0.1.0")]
    [MatchPciClass(0x01, 0x06, 0x01)]
    [MatchBus("ahci-disk")]
    [Provides(typeof(IBlockDevice))]
    [BootStart]
    [Requires(DriverResources.Mmio | DriverResources.Dma)]
    internal sealed class AhciDriver : DiskControllerDriver
    {
        private const int RegistersBar = 5;

        private static int Main() => DriverHost.Run(new AhciDriver());

        protected override string DiskKey => "bus:ahci-disk";

        protected override Status Open(DeviceContext device, out IDiskController controller, out Irq irq)
        {
            controller = null;
            irq = null;
            var status = device.Configuration(out var config);
            if (status != Status.Ok)
                return status;
            config.Enable(PciCommand.MemorySpace);
            status = device.MapBar(config, RegistersBar, out var registers);
            if (status != Status.Ok)
                return status;
            irq = ControllerInterrupt.Open(device, config, registers, RegistersBar);
            var alerts = irq == null ? null : new PortAlerts();
            status = AhciController.Open(registers, (bytes, isBelow4GiB) => device.AllocateDma(bytes, out var buffer, isBelow4GiB) == Status.Ok ? buffer : null,
                port => new CompletionWait(alerts?.WaitFor(port)), port => alerts?.Wake(port), alerts != null, out var opened,
                mayUse =>
                {
                    if (mayUse)
                        config.Enable(PciCommand.BusMaster);
                    else
                        config.Disable(PciCommand.BusMaster);
                });
            if (status != Status.Ok)
                return status;
            controller = opened;
            if (alerts == null)
                return Status.Ok;
            var listening = new ListeningController(opened, irq, alerts);
            controller = listening;
            return listening.Listen() ? Status.Ok : Status.QuotaExceeded;
        }

        /// <summary>A controller with the thread that takes its interrupt for all its ports.</summary>
        private sealed class ListeningController : IDiskController
        {
            private const ulong WaitMilliseconds = 1000;

            private readonly AhciController _controller;
            private readonly Irq _irq;
            private readonly PortAlerts _alerts;
            private Thread _listener;
            private volatile bool _stopping;

            public ListeningController(AhciController controller, Irq irq, PortAlerts alerts)
            {
                _controller = controller;
                _irq = irq;
                _alerts = alerts;
            }

            public bool Listen() => (_listener = Thread.Start(Run)) != null;

            public Status FindDisks(System.Collections.Generic.List<IDisk> disks) => _controller.FindDisks(disks);

            public Status WaitForChanges(System.Collections.Generic.List<IDisk> gone, System.Collections.Generic.List<IDisk> found) => _controller.WaitForChanges(gone, found);

            public int SlotOf(IDisk disk) => _controller.SlotOf(disk);

            public void PowerOff(IDisk disk) => _controller.PowerOff(disk);

            public void Suspend() => _controller.Suspend();

            public void Resume() => _controller.Resume();

            public void Cancel() => _controller.Cancel();

            // The listener reads registers, so it ends before they go.
            public void Stop(bool surprise)
            {
                _stopping = true;
                _listener.Join();
                _controller.Stop(surprise);
                _alerts.Close();
            }

            private void Run()
            {
                while (!_stopping)
                {
                    var status = _irq.Wait(WaitMilliseconds);
                    if (status == Status.Ok)
                        _controller.OnInterrupt();
                    else if (status != Status.TimedOut && status != Status.WouldBlock)
                        return;
                }
            }
        }

        /// <summary>A notification for each port, which its request waits on, and one for the controller's watcher.</summary>
        private sealed class PortAlerts
        {
            private const ulong Bit = 1;
            private const ulong NanosecondsPerMillisecond = 1_000_000;

            private readonly Notification[] _ports = new Notification[AhciController.Watcher + 1];

            /// <summary>Null when no notification can be made: the port then polls.</summary>
            public System.Func<ulong, Status> WaitFor(int port)
            {
                var made = Notification.Create(out var status);
                if (status != Status.Ok)
                    return null;
                _ports[port] = made;
                return milliseconds => made.Wait(milliseconds * NanosecondsPerMillisecond, out _);
            }

            public void Wake(int port)
            {
                if (_ports[port].IsValid)
                    _ports[port].Signal(Bit);
            }

            public void Close()
            {
                foreach (var port in _ports)
                {
                    if (port.IsValid)
                        port.Close();
                }
            }
        }
    }
}
