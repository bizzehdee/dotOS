using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Drivers.Usb.Host;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Usb.Dwc2
{
    /// <summary>
    /// The USB host controller of the Raspberry Pi 3 and Zero 2 W (#132), a DesignWare Hi-Speed USB 2.0 On-The-Go, and the bus behind it. In the initrd,
    /// since the system's volume may be on a USB drive.
    /// </summary>
    [Driver("dwc2", Version = "0.1.0", Kind = DriverKind.Bus)]
    [MatchDeviceTree("brcm,bcm2835-usb")]
    [MatchDeviceTree("brcm,bcm2708-usb")]
    [BootStart]
    [Requires(DriverResources.Mmio | DriverResources.Irq | DriverResources.Dma)]
    internal sealed class Dwc2Driver : IDriver
    {
        private readonly List<AttachedController> _controllers = new List<AttachedController>();
        private readonly UsbServer _server = new UsbServer();
        private Endpoint _endpoint;

        private static int Main() => DriverHost.Run(new Dwc2Driver());

        public Status Start()
        {
            _endpoint = Endpoint.Create(out var status);
            if (status != Status.Ok)
                return status;
            return Thread.Start(() => IpcServer.Serve(_endpoint, new UsbInterfaceDispatcher(_server))) == null ? Status.QuotaExceeded : Status.Ok;
        }

        public Status AddDevice(DeviceContext device)
        {
            var status = AttachedController.Start(device, _server, _endpoint, out var controller);
            if (status == Status.Ok)
                _controllers.Add(controller);
            else
                Debug.Print("device " + device.Id + (status == Status.NotFound ? ": no controller answers; the firmware may not have switched it on" : " is no controller this drives: " + ((ulong)status).ToString()));
            return status;
        }

        public Status RemoveDevice(DeviceContext device, bool surprise)
        {
            var index = _controllers.FindIndex(each => each.Id == device.Id);
            if (index < 0)
                return Status.InvalidArgument;
            _controllers[index].Stop(surprise);
            _controllers.RemoveAt(index);
            return Status.Ok;
        }

        public Status Stop()
        {
            foreach (var each in _controllers)
                each.Stop(surprise: false);
            _controllers.Clear();
            return Status.Ok;
        }

        // These boards have nothing that sleeps and wakes up again.
        public Status Suspend() => Status.NotImplemented;
    }
}
