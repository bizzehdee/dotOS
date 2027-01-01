using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Drivers.Block;
using DotOS.Drivers.Usb.Host;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Usb.Xhci
{
    /// <summary>
    /// USB host controllers (#81), and the bus behind them (#82): it finds the devices, also behind hubs, and reports each of their interfaces
    /// for a class driver, which reaches the device through it. In the initrd: the system may have been started from a USB stick (#136).
    /// </summary>
    [Driver("xhci", Version = "0.1.0", Kind = DriverKind.Bus)]
    [MatchPciClass(0x0C, 0x03, 0x30)]
    [BootStart]
    [Requires(DriverResources.Mmio | DriverResources.Dma)]
    internal sealed class XhciDriver : IDriver, IResumableDriver
    {
        private readonly List<AttachedController> _controllers = new List<AttachedController>();
        private readonly UsbServer _server = new UsbServer();
        private Endpoint _endpoint;

        private static int Main() => DriverHost.Run(new XhciDriver());

        public Status Start()
        {
            _endpoint = Endpoint.Create(out var status);
            if (status != Status.Ok)
                return status;
            // One thread for the interfaces of all controllers: no call waits for a device.
            return Thread.Start(() => IpcServer.Serve(_endpoint, new UsbInterfaceDispatcher(_server))) == null ? Status.QuotaExceeded : Status.Ok;
        }

        public Status AddDevice(DeviceContext device)
        {
            var status = AttachedController.Start(device, _server, _endpoint, out var controller);
            if (status == Status.Ok)
                _controllers.Add(controller);
            else
                Debug.Print("device " + device.Id + " is no controller this drives: " + ((ulong)status).ToString());
            return status;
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

        public Status Suspend()
        {
            var status = Status.Ok;
            foreach (var controller in _controllers)
            {
                if (status == Status.Ok)
                    status = controller.Suspend();
            }

            // Those that sleep already go on, as Device does not ask them to when this one refuses.
            if (status != Status.Ok)
                Resume();
            return status;
        }

        public Status Resume()
        {
            foreach (var controller in _controllers)
                controller.Resume();
            return Status.Ok;
        }
    }
}
