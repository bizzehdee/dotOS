#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>
    /// The whole TCP/IP stack (#88), without threads: frames and the time go in, frames come out at each interface's <see cref="ILink"/>. One
    /// caller at a time; each call says what time it is, and <see cref="NextDeadline"/> when the next has to come at the latest.
    /// </summary>
    internal sealed class NetworkStack
    {
        private const string LoopbackName = "loopback";
        private const int LoopbackMtu = 1500;
        private const int LoopbackPrefixLength = 8;
        private const int MostMtu = 1500;                   // what a Packet has room for
        private const int LeastMtu = 576;                   // what everybody has to take, RFC 791
        private const int MostLoopbackPackets = 64;         // in one go: two programs that only talk to each other must not keep the rest waiting

        private readonly StackState _state;
        private readonly LoopbackLink _loopback;
        private readonly Arp _arp;
        private readonly List<DhcpClient> _dhcp = new List<DhcpClient>();
        private readonly byte[] _pingContent = new byte[PingTable.ContentBytes];
        private ulong _lastInterface;

        public NetworkStack(Func<ulong> random)
        {
            var packets = new PacketPool();
            _loopback = new LoopbackLink(packets);
            // The loopback interface has no neighbours to ask for, but every interface has a cache.
            var loopback = new NetInterface(++_lastInterface, LoopbackName, 0, LoopbackMtu, _loopback, true, NoNeighbours.Instance) { IsUp = true };
            loopback.Add(new InterfaceAddress(IpAddress.Loopback4, IpPrefix.OfV4(IpAddress.Loopback4, LoopbackPrefixLength)));
            _state = new StackState(random, packets, loopback);
            _state.Interfaces.Add(loopback);
            _arp = new Arp(_state);
            Ipv4 = new Ipv4(_state);
            Udp = new Udp(_state, Ipv4);
            Ipv4.Register(Udp.Protocol, Udp);
        }

        public Ipv4 Ipv4 { get; }

        public Udp Udp { get; }

        /// <summary>Goes up whenever an interface, an address or a route comes or goes.</summary>
        public ulong Changes => _state.Changes;

        public IReadOnlyList<NetInterface> Interfaces => _state.Interfaces;

        public RouteTable Routes => _state.Routes;

        /// <summary>Where a link gives back what it has sent.</summary>
        public PacketPool Packets => _state.Packets;

        /// <summary>Null when the card cannot carry IP.</summary>
        public NetInterface? AddInterface(string name, ulong hardwareAddress, int mtu, ILink link)
        {
            if (mtu < LeastMtu || !Ethernet.IsStation(hardwareAddress))
                return null;
            var added = new NetInterface(++_lastInterface, name, hardwareAddress, Math.Min(mtu, MostMtu), link, false, _arp);
            _state.Interfaces.Add(added);
            _state.Changes++;
            return added;
        }

        /// <summary>Has a server give the interface its IPv4 address, now or once it has a link.</summary>
        public void ConfigureByItself(NetInterface through, ulong now)
        {
            _state.Now = now;
            var client = new DhcpClient(this, _state, Udp, _arp, through);
            _dhcp.Add(client);
            if (through.IsUp)
                client.Start();
        }

        /// <summary>Gives back the addresses that servers gave, as the system stops.</summary>
        public void ReleaseAddresses(ulong now)
        {
            _state.Now = now;
            for (var i = 0; i < _dhcp.Count; i++)
                _dhcp[i].Release();
        }

        public void RemoveInterface(NetInterface gone, ulong now)
        {
            SetLink(gone, false, now);
            var client = _dhcp.Find(one => one.IsFor(gone));
            if (client != null)
            {
                Udp.Close(client);
                _dhcp.Remove(client);
            }

            _state.Routes.RemoveAll(gone);
            _state.Interfaces.Remove(gone);
            _state.Changes++;
        }

        /// <summary>Whether there is a cable. Its neighbours are forgotten without one: the next may lead elsewhere.</summary>
        public void SetLink(NetInterface changed, bool isUp, ulong now)
        {
            _state.Now = now;
            if (changed.IsUp == isUp)
                return;
            changed.IsUp = isUp;
            _state.Changes++;
            var client = _dhcp.Find(one => one.IsFor(changed));
            if (isUp)
            {
                client?.Start();
                return;
            }

            client?.Stop();
            changed.Neighbours4.Clear(_state);
            Ipv4.Forget(changed);
        }

        /// <summary>Gives an interface its IPv4 address and routes, in place of those it had.</summary>
        /// <param name="gateway">Unspecified when nothing beyond the cable can be reached.</param>
        /// <returns>False when there are too many routes: then it has none.</returns>
        public bool SetAddress4(NetInterface changed, IpAddress address, int prefixLength, IpAddress gateway)
        {
            ClearAddress4(changed);
            var prefix = IpPrefix.OfV4(address, prefixLength);
            changed.Add(new InterfaceAddress(address, prefix));
            _state.Changes++;
            if (_state.Routes.TryAdd(new Route(prefix, changed, IpAddress.Any4))
                && (gateway.IsUnspecified || _state.Routes.TryAdd(new Route(IpPrefix.OfV4(IpAddress.Any4, 0), changed, gateway))))
                return true;
            ClearAddress4(changed);
            return false;
        }

        public void ClearAddress4(NetInterface changed)
        {
            if (!changed.TryGetV4(out var address))
                return;
            _state.Changes++;
            _state.Routes.RemoveV4(changed);
            changed.Neighbours4.Clear(_state);
            Ipv4.Forget(changed);
            changed.Remove(address);
        }

        /// <summary>A frame that arrived. Nothing in it is believed.</summary>
        /// <param name="isChecksumGood">The card checked that of TCP or UDP.</param>
        public void Receive(NetInterface through, ReadOnlySpan<byte> frame, bool isChecksumGood, ulong now)
        {
            _state.Now = now;
            if (!through.IsUp || frame.Length < Ethernet.HeaderBytes)
                return;
            var destination = Ethernet.DestinationOf(frame);
            if ((destination != through.HardwareAddress && !Ethernet.IsGroup(destination)) || !Ethernet.IsStation(Ethernet.SourceOf(frame)))
                return;
            switch (Ethernet.TypeOf(frame))
            {
                case Ethernet.Arp:
                    _arp.Receive(through, frame);
                    break;
                case Ethernet.Ipv4:
                    Ipv4.Receive(through, frame.Slice(Ethernet.HeaderBytes), Ethernet.IsGroup(destination), isChecksumGood);
                    break;
            }

            ReceiveOwn();
        }

        /// <summary>Does what is due, also what calls for the machine itself left behind.</summary>
        public void Tick(ulong now)
        {
            _state.Now = now;
            for (var i = 0; i < _state.Interfaces.Count; i++)
                _state.Interfaces[i].Neighbours4.Tick(_state);
            Ipv4.Tick();
            _state.Pings.Tick(now);
            for (var i = 0; i < _dhcp.Count; i++)
                _dhcp[i].Tick();
            ReceiveOwn();
        }

        /// <summary>When <see cref="Tick"/> has something to do, or <see cref="StackState.Never"/>.</summary>
        public ulong NextDeadline()
        {
            if (!_loopback.IsEmpty)
                return _state.Now;
            var next = Math.Min(Ipv4.NextDeadline(), _state.Pings.NextDeadline());
            for (var i = 0; i < _state.Interfaces.Count; i++)
                next = Math.Min(next, _state.Interfaces[i].Neighbours4.NextDeadline());
            for (var i = 0; i < _dhcp.Count; i++)
                next = Math.Min(next, _dhcp[i].NextDeadline);
            return next;
        }

        /// <summary>Asks for an echo; to be ended with <see cref="EndPing"/>.</summary>
        /// <returns>Null with <see cref="Status.NotFound"/> when there is no way to it, or <see cref="Status.QuotaExceeded"/> when there are too many.</returns>
        public Ping? BeginPing(IpAddress destination, ulong timeout, ulong now, out Status status)
        {
            status = Status.QuotaExceeded;
            _state.Now = now;
            var ping = _state.Pings.Begin(_state, destination, timeout);
            if (ping == null)
                return null;
            PingTable.WriteContent(ping, _pingContent);
            status = destination.IsV4 && Ipv4.Icmp.SendEcho(destination, _pingContent) ? Status.Ok : Status.NotFound;
            if (status == Status.Ok)
                return ping;
            _state.Pings.End(ping);
            return null;
        }

        public void EndPing(Ping ping) => _state.Pings.End(ping);

        private void ReceiveOwn()
        {
            for (var i = 0; i < MostLoopbackPackets && _loopback.TryTake(out var packet); i++)
            {
                // It never left the machine, so nothing can have damaged it.
                Ipv4.Receive(_state.Loopback, packet!.Content, isGroupFrame: false, isChecksumGood: true);
                _state.Packets.Return(packet);
            }
        }
    }
}
