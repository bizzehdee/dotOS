using DotOS.Abi;

namespace DotOS.Drivers.Usb.Hid
{
    /// <summary>USB keyboards and mice (#83), with the boot subclass and without. What they do goes to Input.</summary>
    [Driver("usb-hid", Version = "0.1.0")]
    [MatchUsbClass(3, 0, 0)]
    [MatchUsbClass(3, 0, 1)]
    [MatchUsbClass(3, 0, 2)]
    [MatchUsbClass(3, 1, 0)]
    [MatchUsbClass(3, 1, 1)]
    [MatchUsbClass(3, 1, 2)]
    [Feeds(DriverFeeds.Input)]
    internal sealed class HidDriver : IDriver, IResumableDriver
    {
        private readonly UsbWorkers _devices = new UsbWorkers();

        private static int Main() => DriverHost.Run(new HidDriver());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            var status = device.Input(out var input);
            return status == Status.Ok ? _devices.Add(device, (link, log) => new HidDevice(link, input, log).Run) : status;
        }

        public Status RemoveDevice(DeviceContext device, bool surprise) => _devices.Remove(device);

        public Status Stop() => _devices.Stop();

        public Status Suspend() => _devices.Suspend();

        public Status Resume() => _devices.Resume();
    }
}
