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
    /// the endpoint, and the firmware's thread runs each request.
    /// </summary>
    internal sealed class DriverRequests : IAcpiDevice
    {
        private readonly Endpoint _endpoint;
        private readonly FirmwareRequests _requests;
        private AmlInterpreter? _interpreter;
        private Action<string>? _log;
        private DeviceObjects? _objects;
        private Fans? _fans;
        private Func<List<FoundDevice>>? _found;

        private DriverRequests(Endpoint endpoint, FirmwareRequests requests)
        {
            _endpoint = endpoint;
            _requests = requests;
        }

        /// <summary>Null when there is no room for it.</summary>
        public static DriverRequests? Serve(Endpoint endpoint, FirmwareRequests requests)
        {
            var served = new DriverRequests(endpoint, requests);
            return Thread.Start(() => IpcServer.Serve(endpoint, new AcpiDeviceDispatcher(served))) == null ? null : served;
        }

        /// <summary>Before the requests start.</summary>
        /// <param name="found">The devices as they are now; asked on the firmware's thread.</param>
        public void Use(AmlInterpreter interpreter, Func<List<FoundDevice>> found, Action<string> log)
        {
            _interpreter = interpreter;
            _log = log;
            _objects = new DeviceObjects(interpreter);
            _fans = new Fans(interpreter, log);
            _found = found;
        }

        /// <summary>A handle for the device's driver; not valid for a device that offers nothing.</summary>
        public Endpoint Lend(FoundDevice device)
        {
            if (device.Node == null || (device.Events == null && !DeviceObjects.Has(device.Node)))
                return default;
            return _endpoint.ForLending(device.Badge, out _);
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

        public Status HandleEvent(byte interrupt) => AskDevice(device =>
        {
            AmlResult result = default;
            if (device.Events?.TryRun(_interpreter!, interrupt, out result) != true)
                return Status.NotFound;
            if (result.Error == AmlError.None)
                return Status.Ok;
            _log!("an event of " + device.Path + " failed: " + AmlErrors.Describe(result.Error));
            return Status.WrongType;
        });

        private Status Ask(Func<AmlNode, Status> request) => AskDevice(device => request(device.Node!));

        private Status AskDevice(Func<FoundDevice, Status> request)
        {
            var badge = IpcServer.CallerBadge;
            return _requests.Ask(() =>
            {
                var device = FoundDevice.WithBadge(_found!(), badge);
                return device?.Node == null || device.Node.IsRemoved ? Status.DeviceRemoved : request(device);
            });
        }
    }
}
