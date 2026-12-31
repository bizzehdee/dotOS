#nullable enable
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.Drivers.Usb.Host
{
    /// <summary>What Device was told of behind a controller (#82). Only the controller's worker uses it.</summary>
    internal sealed class UsbChildren
    {
        private readonly DeviceContext _device;
        private readonly UsbServer _server;
        private readonly Endpoint _endpoint;
        private readonly Dictionary<ulong, ulong> _badges = new Dictionary<ulong, ulong>();    // by child

        public UsbChildren(DeviceContext device, UsbServer server, Endpoint endpoint)
        {
            _device = device;
            _server = server;
            _endpoint = endpoint;
        }

        public Status Report(string matchKeys, UsbSession session, out ulong child)
        {
            child = 0;
            var status = _device.ReportChild(matchKeys, out var builder);
            if (status != Status.Ok)
                return status;
            var badge = _server.Add(session);
            status = builder.UsbInterface(_endpoint, badge);
            if (status == Status.Ok && TryNetworkAddress(matchKeys, session.Device.Name, out var address))
                status = builder.NetworkAddress(address, 0, 0);
            if (status == Status.Ok)
                status = builder.Commit();
            if (status != Status.Ok)
            {
                _server.Remove(badge);
                _device.RemoveChild(builder.Id, surprise: true);
                return status;
            }

            child = builder.Id;
            _badges[child] = badge;
            return Status.Ok;
        }

        // The keys begin with usb:vvvv:pppp.
        private bool TryNetworkAddress(string matchKeys, string ports, out ulong address)
        {
            const int vendor = 4;
            const int product = 9;
            const int digits = 4;
            var place = UsbPlace.Of(ports, matchKeys.Substring(vendor, digits), matchKeys.Substring(product, digits));
            address = 0;
            for (var i = 0; place != 0 && _device.TryDescribe(ResourceKind.NetworkAddress, i, out address, out var wanted); i++)
            {
                if (wanted == place)
                    return true;
            }

            return false;
        }

        public void Remove(ulong child)
        {
            if (_badges.TryGetValue(child, out var badge))
                _server.Remove(badge);
            _badges.Remove(child);
            _device.RemoveChild(child, surprise: true);
        }
    }
}
