using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Drivers.Block;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.Usb.Xhci
{
    /// <summary>USB host controllers (#81). It looks after the ports and what is plugged into them; what the devices are for comes with #82.</summary>
    [Driver("xhci", Version = "0.1.0")]
    [MatchPciClass(0x0C, 0x03, 0x30)]
    [Requires(DriverResources.Mmio | DriverResources.Dma)]
    internal sealed class XhciDriver : IDriver
    {
        private const int RegistersBar = 0;

        private readonly List<Attached> _controllers = new List<Attached>();

        private static int Main() => DriverHost.Run(new XhciDriver());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            var status = device.Configuration(out var config);
            if (status != Status.Ok)
                return status;
            // Until it is reset it may still have the rings of a driver that was killed, in memory that is somebody else's now (#169).
            config.Disable(PciCommand.BusMaster);
            config.Enable(PciCommand.MemorySpace);
            status = device.MapBar(config, RegistersBar, out var registers);
            if (status != Status.Ok)
                return status;
            var irq = ControllerInterrupt.Open(device, config, registers, RegistersBar);
            status = XhciController.Open(registers, (bytes, isLow) => device.AllocateDma(bytes, out var buffer, isLow) == Status.Ok ? buffer : null,
                new CompletionWait(irq == null ? null : irq.Wait), line => Debug.Print("device " + device.Id + ": " + line), () => config.Enable(PciCommand.BusMaster), out var controller);
            var worker = status == Status.Ok ? Thread.Start(controller.Run) : null;
            if (worker == null)
            {
                Debug.Print("device " + device.Id + " is no controller this drives: " + ((ulong)status).ToString());
                irq?.Close();
                return status == Status.Ok ? Status.QuotaExceeded : status;
            }

            _controllers.Add(new Attached(device.Id, controller, worker, irq));
            return Status.Ok;
        }

        public Status RemoveDevice(DeviceContext device, bool surprise)
        {
            var index = _controllers.FindIndex(each => each.Id == device.Id);
            if (index < 0)
                return Status.InvalidArgument;
            var controller = _controllers[index];
            _controllers.RemoveAt(index);
            controller.Stop(surprise);
            return Status.Ok;
        }

        public Status Stop()
        {
            foreach (var controller in _controllers)
                controller.Stop(surprise: false);
            _controllers.Clear();
            return Status.Ok;
        }

        public Status Suspend() => Status.NotImplemented;

        private sealed class Attached
        {
            private readonly XhciController _controller;
            private readonly Thread _worker;
            private readonly Irq _irq;

            public Attached(ulong id, XhciController controller, Thread worker, Irq irq)
            {
                Id = id;
                _controller = controller;
                _worker = worker;
                _irq = irq;
            }

            public ulong Id { get; }

            public void Stop(bool surprise)
            {
                _controller.Cancel();
                _worker.Join();
                _controller.Stop(surprise);
                _irq?.Close();
            }
        }
    }
}
