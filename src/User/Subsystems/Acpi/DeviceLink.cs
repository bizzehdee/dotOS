#nullable enable
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.AcpiSubsystem.Devices;
using DotKernel.AcpiSubsystem.Events;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.AcpiSubsystem
{
    /// <summary>The Device that Init named last (#66): it is told of the firmware's devices and of what happens to them.</summary>
    internal sealed class DeviceLink : IDeviceEvents
    {
        // Device allows each driver 10 s, and there can be several behind what is ejected.
        private const ulong EjectNanoseconds = 60_000_000_000;

        private readonly Endpoint _endpoint;
        private readonly DeviceManagerProxy _devices;
        private readonly AcpiHost _host;
        private readonly DriverRequests _requests;

        public DeviceLink(Endpoint endpoint, AcpiHost host, DriverRequests requests)
        {
            _requests = requests;
            _endpoint = endpoint;
            _devices = new DeviceManagerProxy(endpoint);
            _host = host;
        }

        public void Close() => _endpoint.Close();

        public void Report(List<FoundDevice> found) => new DeviceReporter(_devices, _requests.Lend, _host.Print).Report(found);

        public void Notify(string name, ulong value) => Check(_devices.NotifyDevice(name, (uint)value), name);

        public void CheckSlot(string bridge, uint bus, uint device) => Check(_devices.CheckSlot(bridge, bus, device), bridge);

        public bool EjectSlot(string bridge, uint bus, uint device) => Wait(bridge, done => _devices.EjectSlot(bridge, bus, device, done));

        public bool Eject(string name, bool surprise) => Wait(name, done => _devices.EjectDevice(name, surprise, done));

        private bool Wait(string name, System.Func<Notification, Status> ask)
        {
            var done = Notification.Create(out var status);
            if (status != Status.Ok)
                return false;
            var theirs = done.ForSignalling(out status);
            if (status == Status.Ok)
            {
                status = ask(theirs);
                theirs.Close();
            }

            ulong answer = 0;
            // Device does not have it, so nobody uses it.
            var isFree = status == Status.NotFound;
            if (status == Status.Ok)
                isFree = done.Wait(EjectNanoseconds, out answer) == Status.Ok && (answer & IDeviceManager.EjectedBit) != 0;
            else if (!isFree)
                Check(status, name);
            done.Close();
            return isFree;
        }

        private void Check(Status status, string name)
        {
            if (status != Status.Ok)
                _host.Print("Device did not take an event of " + name + ": " + ((ulong)status).ToString());
        }
    }
}
