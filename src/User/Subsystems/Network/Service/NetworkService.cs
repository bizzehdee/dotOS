#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>What the Network subsystem does for others (#88).</summary>
    internal sealed class NetworkService : INetwork
    {
        private const int MostWatchers = 16;

        private readonly StackRunner _runner;
        private readonly UdpSockets _udp;
        private readonly TcpSockets _tcp;
        private readonly TcpListeners _listeners;
        private readonly List<Watcher> _watchers = new List<Watcher>();
        private readonly CallersRequests<Ping> _pings;
        private readonly CallersRequests<Lookup> _lookups;

        public NetworkService(StackRunner runner, UdpSockets udp, TcpSockets tcp, TcpListeners listeners)
        {
            _runner = runner;
            _udp = udp;
            _tcp = tcp;
            _listeners = listeners;
            _pings = new CallersRequests<Ping>(runner.Stack.EndPing);
            _lookups = new CallersRequests<Lookup>(runner.Stack.Resolver.End);
            runner.Changed = TellWatchers;
            runner.Worked = Sweep;
        }

        public Status NextInterface(ulong after, out ulong number, out string name, out bool isUp, out ulong hardwareAddress, out uint mtu)
        {
            number = hardwareAddress = 0;
            name = string.Empty;
            isUp = false;
            mtu = 0;
            if (!MayLook())
                return Status.MissingRights;
            _runner.Enter();
            NetInterface? next = null;
            foreach (var each in _runner.Stack.Interfaces)
            {
                if (each.Number > after && (next == null || each.Number < next.Number))
                    next = each;
            }

            if (next != null)
            {
                number = next.Number;
                name = next.Name;
                isUp = next.IsUp;
                hardwareAddress = next.HardwareAddress;
                mtu = (uint)next.Mtu;
            }

            _runner.Leave();
            return next == null ? Status.NotFound : Status.Ok;
        }

        public Status AddressAt(ulong networkInterface, uint index, out ulong high, out ulong low, out uint prefixLength)
        {
            high = low = 0;
            prefixLength = 0;
            if (!MayLook())
                return Status.MissingRights;
            var status = Status.NotFound;
            _runner.Enter();
            foreach (var each in _runner.Stack.Interfaces)
            {
                if (each.Number != networkInterface)
                    continue;
                foreach (var own in each.Addresses)
                {
                    if (own.State == AddressState.Tentative || index-- != 0)
                        continue;
                    high = own.Address.High;
                    low = own.Address.Low;
                    prefixLength = (uint)own.Prefix.Length;
                    status = Status.Ok;
                    break;
                }
            }

            _runner.Leave();
            return status;
        }

        public Status RouteAt(uint index, out ulong networkInterface, out ulong high, out ulong low, out uint prefixLength, out ulong gatewayHigh, out ulong gatewayLow)
        {
            networkInterface = high = low = gatewayHigh = gatewayLow = 0;
            prefixLength = 0;
            if (!MayLook())
                return Status.MissingRights;
            _runner.Enter();
            var routes = _runner.Stack.Routes.All;
            var isThere = index < (uint)routes.Count;
            if (isThere)
            {
                var route = routes[(int)index];
                networkInterface = route.Interface.Number;
                high = route.Prefix.Address.High;
                low = route.Prefix.Address.Low;
                prefixLength = (uint)route.Prefix.Length;
                gatewayHigh = route.Gateway.High;
                gatewayLow = route.Gateway.Low;
            }

            _runner.Leave();
            return isThere ? Status.Ok : Status.NotFound;
        }

        public Status Watch(Notification changed)
        {
            var badge = IpcServer.CallerBadge;
            var status = MayLook() ? Status.Ok : Status.MissingRights;
            if (status == Status.Ok)
            {
                _runner.Enter();
                var index = _watchers.FindIndex(watcher => watcher.Badge == badge);
                if (index >= 0)
                {
                    _watchers[index].Changed.Close();
                    _watchers.RemoveAt(index);
                }

                if (_watchers.Count == MostWatchers)
                    status = Status.QuotaExceeded;
                else
                    _watchers.Add(new Watcher(badge, changed));
                _runner.Leave();
            }

            if (status == Status.Ok)
                changed.Signal(INetwork.SignalBit);         // what is there already
            else
                changed.Close();
            return status;
        }

        public Status BeginPing(ulong high, ulong low, uint milliseconds, Notification done, out ulong ping)
        {
            ping = 0;
            var status = !MayReach() ? Status.MissingRights : milliseconds is 0 or > INetwork.MaxPingMilliseconds ? Status.InvalidArgument : Status.Ok;
            if (status == Status.Ok)
            {
                _runner.Enter();
                var begun = _runner.Stack.BeginPing(new IpAddress(high, low), milliseconds * StackState.Millisecond, _runner.Now, out status);
                if (begun != null)
                {
                    ping = _pings.Add(begun, done);
                }

                _runner.Leave();
            }

            if (status != Status.Ok)
                done.Close();
            return status;
        }

        public Status EndPing(ulong ping, out PingResult result, out ulong nanoseconds)
        {
            result = PingResult.TimedOut;
            nanoseconds = 0;
            _runner.Enter();
            var status = _pings.TryTake(ping, out var ended);
            _runner.Leave();
            if (ended == null)
                return status;
            result = ended.State switch
            {
                PingState.Answered => PingResult.Answered,
                PingState.Failed => PingResult.Unreachable,
                _ => PingResult.TimedOut,
            };
            nanoseconds = ended.Nanoseconds;
            return status;
        }

        public Status ServerAt(ServerKind kind, uint index, out ulong networkInterface, out ulong high, out ulong low)
        {
            networkInterface = high = low = 0;
            if (!MayLook())
                return Status.MissingRights;
            var status = Status.NotFound;
            _runner.Enter();
            foreach (var server in _runner.Stack.Servers.All)
            {
                if (server.Kind != kind || index-- != 0)
                    continue;
                networkInterface = server.Interface.Number;
                high = server.Address.High;
                low = server.Address.Low;
                status = Status.Ok;
                break;
            }

            _runner.Leave();
            return status;
        }

        public Status BeginLookup(string name, AddressKinds kinds, Notification done, out ulong lookup)
        {
            lookup = 0;
            var status = MayReach() ? Status.Ok : Status.MissingRights;
            if (status == Status.Ok)
            {
                _runner.Enter();
                var begun = _runner.Stack.Resolver.Begin(name ?? string.Empty, kinds, out status);
                if (begun != null)
                {
                    lookup = _lookups.Add(begun, done);
                    // It may be known already, and then nothing wakes the thread.
                    _lookups.Sweep(_runner.Now);
                }

                _runner.Leave();
            }

            if (status != Status.Ok)
                done.Close();
            return status;
        }

        public Status EndLookup(ulong lookup, out LookupResult result, out byte[] addresses)
        {
            result = LookupResult.NoAnswer;
            addresses = Array.Empty<byte>();
            _runner.Enter();
            var status = _lookups.TryTake(lookup, out var ended);
            _runner.Leave();
            if (ended == null)
                return status;
            result = ended.Result;
            addresses = new byte[ended.Addresses.Count * INetwork.AddressBytes];
            for (var i = 0; i < ended.Addresses.Count; i++)
                ended.Addresses[i].WriteV6(addresses.AsSpan(i * INetwork.AddressBytes));
            return status;
        }

        public Status OpenUdp(ulong high, ulong low, ushort port, Notification arrived, out Endpoint socket, out ushort ownPort)
        {
            socket = default;
            ownPort = port;
            if (!MayReach())
            {
                arrived.Close();
                return Status.MissingRights;
            }

            var status = _udp.Open(new IpAddress(high, low), ref ownPort, arrived, out socket);
            if (status == Status.Ok)
                IpcServer.ReleaseAfterReply(socket.Handle);
            return status;
        }

        public Status OpenTcp(ulong high, ulong low, ushort port, Notification changed, out Endpoint socket)
        {
            socket = default;
            if (!MayReach())
            {
                changed.Close();
                return Status.MissingRights;
            }

            var status = _tcp.Open(new IpAddress(high, low), port, changed, out socket);
            if (status == Status.Ok)
                IpcServer.ReleaseAfterReply(socket.Handle);
            return status;
        }

        public Status ListenTcp(ulong high, ulong low, ushort port, Notification arrived, out Endpoint listener, out ushort ownPort)
        {
            listener = default;
            ownPort = port;
            if (!MayReach())
            {
                arrived.Close();
                return Status.MissingRights;
            }

            var status = _listeners.Open(new IpAddress(high, low), ref ownPort, arrived, out listener);
            if (status == Status.Ok)
                IpcServer.ReleaseAfterReply(listener.Handle);
            return status;
        }

        private static bool MayLook() => ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Subscriber | ServiceRoles.Network);

        private static bool MayReach() => ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Network);

        private void TellWatchers()
        {
            for (var i = _watchers.Count - 1; i >= 0; i--)
            {
                if (_watchers[i].Changed.Signal(INetwork.SignalBit) == Status.Ok)
                    continue;
                _watchers[i].Changed.Close();
                _watchers.RemoveAt(i);
            }
        }

        private void Sweep(ulong now)
        {
            _pings.Sweep(now);
            _lookups.Sweep(now);
            _udp.SweepSometimes(now);
            _listeners.SweepSometimes(now);
            _tcp.SweepSometimes(now);
        }

        private sealed class Watcher
        {
            public Watcher(ulong badge, Notification changed)
            {
                Badge = badge;
                Changed = changed;
            }

            public ulong Badge { get; }

            public Notification Changed { get; }
        }
    }
}
