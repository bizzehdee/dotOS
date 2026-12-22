using DotKernel.Abi;
using DotKernel.Drivers;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DkDriver
{
    /// <summary>
    /// The driver as the Device subsystem runs it. The attributes become its manifest: what it matches (here QEMU's
    /// teaching device, <c>-device edu</c>), what it publishes, and the only resources it is given. Everything that can be
    /// tested without a device is in FactorialDevice.cs.
    /// </summary>
    [Driver("DK_DRIVER_NAME", Version = "0.1.0")]
    [MatchPci(0x1234, 0x11E8)]
    [Provides(typeof(IFactorial))]
    [BootStart]
    [Requires(DriverResources.Mmio)]
    internal sealed class Program : IDriver
    {
        private const int MaxDevices = 4;
        private readonly ulong[] _ids = new ulong[MaxDevices];
        private readonly Endpoint[] _endpoints = new Endpoint[MaxDevices];
        private readonly FactorialDevice[] _devices = new FactorialDevice[MaxDevices];

        private static int Main() => DriverHost.Run(new Program());

        public Status Start() => Status.Ok;

        public Status AddDevice(DeviceContext device)
        {
            var slot = 0;
            while (slot < MaxDevices && _devices[slot] != null)
                slot++;
            if (slot == MaxDevices)
                return Status.QuotaExceeded;

            var status = device.Configuration(out var config);
            if (status != Status.Ok)
                return status;
            config.Enable(PciCommand.MemorySpace);
            status = device.MapRegisters(0, out var registers);
            if (status != Status.Ok)
                return status;
            status = FactorialDevice.Open(registers, out var opened);
            return status == Status.Ok ? Serve(slot, device, opened) : status;
        }

        public Status RemoveDevice(DeviceContext device, bool surprise)
        {
            for (var i = 0; i < MaxDevices; i++)
            {
                if (_devices[i] == null || _ids[i] != device.Id)
                    continue;
                _devices[i].Retire();           // a request on it finishes first, and later ones give DeviceRemoved
                _endpoints[i].Close();
                _devices[i] = null;
            }

            return Status.Ok;
        }

        public Status Stop() => Status.Ok;

        public Status Suspend() => Status.Ok;

        private Status Serve(int slot, DeviceContext device, FactorialDevice opened)
        {
            var endpoint = Endpoint.Create(out var status);
            if (status != Status.Ok)
                return status;
            if (Thread.Start(() => IpcServer.Serve(endpoint, new FactorialDispatcher(opened))) == null)
            {
                endpoint.Close();
                return Status.QuotaExceeded;
            }

            _ids[slot] = device.Id;
            _endpoints[slot] = endpoint;
            _devices[slot] = opened;
            Debug.Print("drives device " + device.Id);
            return device.Publish(endpoint);
        }
    }
}
