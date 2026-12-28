using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.Usb.Hub
{
    /// <summary>USB hubs (#82): it looks after their ports, and tells the controller's driver what is on them. That one brings the devices up.</summary>
    [Driver("usb-hub", Version = "0.1.0", Kind = DriverKind.Bus)]
    [MatchUsbClass(9, 0, 0)]
    [MatchUsbClass(9, 0, 1)]
    [MatchUsbClass(9, 0, 2)]
    internal sealed class HubDriver : IDriver
    {
        private const ulong NanosecondsPerMillisecond = 1_000_000;

        private readonly List<Attached> _hubs = new List<Attached>();

        private static int Main() => DriverHost.Run(new HubDriver());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            var status = device.UsbInterface(out var usb);
            if (status != Status.Ok)
                return status;
            status = UsbLink.Open(usb, () => Clock.MonotonicNanoseconds / NanosecondsPerMillisecond, out var link);
            return status == Status.Ok ? Add(device.Id, link) : status;
        }

        public Status RemoveDevice(DeviceContext device, bool surprise)
        {
            var index = _hubs.FindIndex(each => each.Id == device.Id);
            if (index < 0)
                return Status.InvalidArgument;
            var hub = _hubs[index];
            _hubs.RemoveAt(index);
            hub.Stop();
            return Status.Ok;
        }

        public Status Stop()
        {
            foreach (var hub in _hubs)
                hub.Stop();
            _hubs.Clear();
            return Status.Ok;
        }

        public Status Suspend() => Status.NotImplemented;

        // The device may take its time, which Device does not wait for.
        private Status Add(ulong id, UsbLink link)
        {
            var hub = new UsbHub(link, line => Debug.Print("device " + id + ": " + line));
            var worker = Thread.Start(hub.Run);
            if (worker == null)
            {
                link.Close();
                return Status.QuotaExceeded;
            }

            _hubs.Add(new Attached(id, link, worker));
            return Status.Ok;
        }

        private sealed class Attached
        {
            private readonly UsbLink _link;
            private readonly Thread _worker;

            public Attached(ulong id, UsbLink link, Thread worker)
            {
                Id = id;
                _link = link;
                _worker = worker;
            }

            public ulong Id { get; }

            public void Stop()
            {
                _link.Cancel();
                _worker.Join();
                _link.Close();
            }
        }
    }
}
