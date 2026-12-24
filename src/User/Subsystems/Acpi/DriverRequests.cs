#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.AcpiSubsystem.Aml;
using DotKernel.AcpiSubsystem.Devices;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.AcpiSubsystem
{
    /// <summary>
    /// <see cref="IAcpiDevice"/> (#67), on an endpoint of its own. The caller's badge says which device it may ask about. One thread serves
    /// the endpoint; each request runs on the thread that runs the firmware's code, since only that one may walk the namespace.
    /// </summary>
    internal sealed class DriverRequests : IAcpiDevice
    {
        private const ulong DoneBit = 1;

        private readonly Endpoint _endpoint;
        private readonly Notification _wake;
        private readonly ulong _wakeBit;
        private readonly Notification _done;
        private volatile bool _isReady;
        private Func<AmlNode, Status>? _request;
        private ulong _badge;
        private Status _status;
        private DeviceObjects? _objects;
        private Fans? _fans;

        private DriverRequests(Endpoint endpoint, Notification wake, ulong wakeBit, Notification done)
        {
            _endpoint = endpoint;
            _wake = wake;
            _wakeBit = wakeBit;
            _done = done;
        }

        /// <summary>Null when there is no room for it.</summary>
        public static DriverRequests? Serve(Endpoint endpoint, Notification wake, ulong wakeBit)
        {
            var done = Notification.Create(out var status);
            if (status != Status.Ok)
                return null;
            var requests = new DriverRequests(endpoint, wake, wakeBit, done);
            return Thread.Start(() => IpcServer.Serve(endpoint, new AcpiDeviceDispatcher(requests))) == null ? null : requests;
        }

        /// <summary>The firmware is initialised, so requests can be answered from here on.</summary>
        public void Start(AmlInterpreter interpreter, Action<string> log)
        {
            _objects = new DeviceObjects(interpreter);
            _fans = new Fans(interpreter, log);
            _isReady = true;
        }

        /// <summary>A handle for the device's driver; not valid for a device that offers nothing.</summary>
        public Endpoint Lend(FoundDevice device)
        {
            if (device.Node == null || !DeviceObjects.Has(device.Node))
                return default;
            return _endpoint.ForLending(device.Badge, out _);
        }

        /// <summary>On the firmware's thread: the request that waits, if any.</summary>
        public void Run(List<FoundDevice> found)
        {
            var request = _request;
            if (request == null)
                return;
            _request = null;
            var node = FoundDevice.WithBadge(found, _badge)?.Node;
            _status = node == null || node.IsRemoved ? Status.DeviceRemoved : request(node);
            _done.Signal(DoneBit);
        }

        public Status Read(AcpiValue what, byte index, out ulong value)
        {
            ulong read = 0;
            var status = Ask(node => _objects!.Read(node, what, index, out read));
            value = read;
            return status;
        }

        public Status BatteryStatus(out uint state, out uint rate, out uint charge, out uint voltage)
        {
            uint s = 0, r = 0, c = 0, v = 0;
            var status = Ask(node => _objects!.BatteryStatus(node, out s, out r, out c, out v));
            state = s;
            rate = r;
            charge = c;
            voltage = v;
            return status;
        }

        public Status BatteryInformation(out uint unit, out uint design, out uint full, out uint warning, out uint low, out uint cycles, out string model,
            out string type, out string maker)
        {
            uint u = 0, d = 0, f = 0, w = 0, l = 0, c = 0;
            string m = string.Empty, t = string.Empty, o = string.Empty;
            var status = Ask(node => _objects!.BatteryInformation(node, out u, out d, out f, out w, out l, out c, out m, out t, out o));
            unit = u;
            design = d;
            full = f;
            warning = w;
            low = l;
            cycles = c;
            model = m;
            type = t;
            maker = o;
            return status;
        }

        public Status WantFans(byte level, bool on) => Ask(node => _fans!.Want(node, level, on));

        private Status Ask(Func<AmlNode, Status> request)
        {
            if (!_isReady)
                return Status.WouldBlock;
            _badge = IpcServer.CallerBadge;
            _request = request;
            _wake.Signal(_wakeBit);
            var waited = _done.Wait(out _);
            return waited == Status.Ok ? _status : waited;
        }
    }
}
