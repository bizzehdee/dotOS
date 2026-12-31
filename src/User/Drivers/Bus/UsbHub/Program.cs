using DotOS.Abi;

namespace DotOS.Drivers.Usb.Hub
{
    /// <summary>USB hubs (#82): it looks after their ports, and tells the controller's driver what is on them. That one brings the devices up. In the initrd: the system's volume may be behind one (#132).</summary>
    [Driver("usb-hub", Version = "0.1.0", Kind = DriverKind.Bus)]
    [MatchUsbClass(9, 0, 0)]
    [MatchUsbClass(9, 0, 1)]
    [MatchUsbClass(9, 0, 2)]
    [BootStart]
    internal sealed class HubDriver : IDriver, IResumableDriver
    {
        private readonly UsbWorkers _hubs = new UsbWorkers();

        private static int Main() => DriverHost.Run(new HubDriver());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device) => _hubs.Add(device, (link, log) => new UsbHub(link, log).Run);

        public Status RemoveDevice(DeviceContext device, bool surprise) => _hubs.Remove(device);

        public Status Stop() => _hubs.Stop();

        public Status Suspend() => _hubs.Suspend();

        public Status Resume() => _hubs.Resume();
    }
}
