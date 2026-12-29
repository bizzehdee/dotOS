#nullable enable
using System;
using System.Collections.Generic;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>
    /// IPv4 (RFC 791, RFC 1122 §3.2). This machine is no router, and takes a packet only on the interface that has its address. Packets with a
    /// source route are dropped.
    /// </summary>
    internal sealed class Ipv4
    {
        private const int HeaderBytes = 20;
        private const int MostPacketBytes = 65535;
        private const byte VersionAndLength = 0x45;
        private const byte TimeToLive = 64;
        private const int LengthAt = 2;
        private const int IdentificationAt = 4;
        private const int FragmentAt = 6;
        private const int TimeToLiveAt = 8;
        private const int ProtocolAt = 9;
        private const int ChecksumAt = 10;
        private const int SourceAt = 12;
        private const int DestinationAt = 16;
        private const int DoNotFragment = 0x4000;
        private const int MoreFragments = 0x2000;
        private const int OffsetMask = 0x1FFF;
        private const int OffsetUnit = 8;
        private const byte EndOfOptions = 0;
        private const byte NoOperation = 1;
        private const byte LooseSourceRoute = 131;
        private const byte StrictSourceRoute = 137;

        private readonly StackState _state;
        private readonly Icmp4 _icmp;
        private readonly Reassembly _fragments = new Reassembly();
        private readonly Dictionary<byte, ITransport> _transports = new Dictionary<byte, ITransport>();

        public Ipv4(StackState state)
        {
            _state = state;
            _icmp = new Icmp4(state, this);
        }

        public Icmp4 Icmp => _icmp;

        public void Register(byte protocol, ITransport transport) => _transports[protocol] = transport;

        public ITransport? TransportFor(byte protocol) => _transports.TryGetValue(protocol, out var transport) ? transport : null;

        /// <param name="isGroupFrame">The frame was for more than this machine.</param>
        public void Receive(NetInterface through, ReadOnlySpan<byte> bytes, bool isGroupFrame, bool isChecksumGood)
        {
            if (!TryReadHeader(bytes, out var headerBytes, out var totalBytes) || InternetChecksum.Of(bytes.Slice(0, headerBytes)) != 0
                || HasSourceRoute(bytes.Slice(HeaderBytes, headerBytes - HeaderBytes)))
                return;
            var datagram = new Datagram
            {
                Interface = through,
                Source = IpAddress.ReadV4(bytes.Slice(SourceAt)),
                Destination = IpAddress.ReadV4(bytes.Slice(DestinationAt)),
                Protocol = bytes[ProtocolAt],
                IsChecksumGood = isChecksumGood,
                Packet = bytes.Slice(0, totalBytes),
                Data = bytes.Slice(headerBytes, totalBytes - headerBytes),
            };
            datagram.IsToMany = !through.IsLoopback && through.IsBroadcast(datagram.Destination);
            // What went to everybody by its frame but to this machine by its address gets past the protection of a network.
            if (!IsPossibleSource(through, datagram.Source) || (!datagram.IsToMany && (isGroupFrame || !IsForUs(through, datagram.Destination))))
                return;

            var fragment = Be.Read16(bytes.Slice(FragmentAt));
            var offset = (fragment & OffsetMask) * OffsetUnit;
            var isLast = (fragment & MoreFragments) == 0;
            if (offset == 0 && isLast)
            {
                Deliver(datagram);
                return;
            }

            if (!isLast && datagram.Data.Length % OffsetUnit != 0)
                return;
            var key = new FragmentKey(through, datagram.Source, datagram.Destination, Be.Read16(bytes.Slice(IdentificationAt)), datagram.Protocol);
            var whole = _fragments.Add(key, datagram.IsToMany, _state.Now, bytes.Slice(0, headerBytes), datagram.Data, offset, isLast);
            if (whole == null)
                return;
            datagram.IsChecksumGood = false;                // the card saw only parts
            datagram.Packet = whole.Packet;
            datagram.Data = whole.Data;
            Deliver(datagram);
            _fragments.Remove(whole);
        }

        /// <summary>Reads what an error quotes of a packet that this machine sent; <paramref name="data"/> is as much as is there.</summary>
        public static bool TryReadQuoted(ReadOnlySpan<byte> bytes, out IpAddress source, out IpAddress destination, out byte protocol, out ReadOnlySpan<byte> data)
        {
            source = default;
            destination = default;
            protocol = 0;
            data = default;
            if (bytes.Length < HeaderBytes || bytes[0] >> 4 != 4)
                return false;
            var headerBytes = (bytes[0] & 0xF) * 4;
            if (headerBytes < HeaderBytes || bytes.Length < headerBytes || (Be.Read16(bytes.Slice(FragmentAt)) & OffsetMask) != 0)
                return false;
            source = IpAddress.ReadV4(bytes.Slice(SourceAt));
            destination = IpAddress.ReadV4(bytes.Slice(DestinationAt));
            protocol = bytes[ProtocolAt];
            data = bytes.Slice(headerBytes);
            return true;
        }

        /// <summary>The address that this machine has towards another; false when there is no way to it.</summary>
        public bool TryFindSource(IpAddress destination, out IpAddress source)
        {
            source = default;
            if (_state.IsOwn(destination) || destination.IsLoopback)
            {
                source = destination;
                return true;
            }

            var route = _state.Routes.Find(destination);
            return route != null && route.Interface.TryGetV4(out source);
        }

        /// <summary>Sends to one machine, in fragments when it is too long for the interface; false when there is no way to it.</summary>
        /// <param name="start">The head of the protocol's own data, with <paramref name="rest"/> behind it.</param>
        public bool Send(byte protocol, IpAddress source, IpAddress destination, ReadOnlySpan<byte> start, ReadOnlySpan<byte> rest)
        {
            if (start.Length + rest.Length > MostPacketBytes - HeaderBytes || !TryFindWay(destination, out var through, out var next))
                return false;
            SendParts(through, next, protocol, source, destination, start, rest);
            return true;
        }

        /// <summary>Sends what fits into one packet, which no router may cut: one for which it is too long says so. False as with <see cref="Send"/>.</summary>
        public bool SendWhole(byte protocol, IpAddress source, IpAddress destination, ReadOnlySpan<byte> start, ReadOnlySpan<byte> rest)
        {
            if (!TryFindWay(destination, out var through, out var next))
                return false;
            var packet = _state.Packets.Take();
            if (packet == null || HeaderBytes + start.Length + rest.Length > through.Mtu)
            {
                if (packet != null)
                    _state.Packets.Return(packet);
                return true;                                // as if it was lost on its way
            }

            packet.Append(start);
            packet.Append(rest);
            AddHeader(packet, protocol, source, destination, 0, DoNotFragment);
            Transmit(through, packet, next);
            return true;
        }

        /// <summary>The longest packet that the interface towards a machine takes; 0 when there is no way.</summary>
        public int MtuTo(IpAddress destination) => TryFindWay(destination, out var through, out _) ? through.Mtu : 0;

        /// <summary>Sends to everybody on an interface's cable, also before it has an address.</summary>
        public void SendToEverybody(NetInterface through, byte protocol, IpAddress source, ReadOnlySpan<byte> start, ReadOnlySpan<byte> rest) =>
            SendParts(through, IpAddress.Broadcast4, protocol, source, IpAddress.Broadcast4, start, rest);

        public void Tick()
        {
            for (var packet = _fragments.FindExpired(_state.Now); packet != null; packet = _fragments.FindExpired(_state.Now))
            {
                if (packet.First.Length != 0 && !packet.IsToMany)
                    _icmp.SendError(packet.First, IpFailure.TimeExceeded);
                _fragments.Remove(packet);
            }
        }

        public ulong NextDeadline() => _fragments.NextDeadline();

        public void Forget(NetInterface through) => _fragments.RemoveAll(through);

        private void SendParts(NetInterface through, IpAddress next, byte protocol, IpAddress source, IpAddress destination, ReadOnlySpan<byte> start, ReadOnlySpan<byte> rest)
        {
            var total = start.Length + rest.Length;
            var most = through.Mtu - HeaderBytes;
            if (total > most)
                most -= most % OffsetUnit;
            var identification = (int)(_state.Random() & 0xFFFF);
            var offset = 0;
            do
            {
                var packet = _state.Packets.Take();
                if (packet == null)
                    return;
                var length = Math.Min(most, total - offset);
                packet.AppendPart(start, rest, offset, length);
                var isLast = offset + length == total;
                AddHeader(packet, protocol, source, destination, identification, (offset / OffsetUnit) | (isLast ? 0 : MoreFragments));
                Transmit(through, packet, next);
                offset += length;
            }
            while (offset < total);
        }

        private static bool TryReadHeader(ReadOnlySpan<byte> bytes, out int headerBytes, out int totalBytes)
        {
            headerBytes = totalBytes = 0;
            if (bytes.Length < HeaderBytes || bytes[0] >> 4 != 4)
                return false;
            headerBytes = (bytes[0] & 0xF) * 4;
            totalBytes = Be.Read16(bytes.Slice(LengthAt));
            return headerBytes >= HeaderBytes && totalBytes >= headerBytes && totalBytes <= bytes.Length;
        }

        private static bool HasSourceRoute(ReadOnlySpan<byte> options)
        {
            var at = 0;
            while (at < options.Length && options[at] != EndOfOptions)
            {
                if (options[at] == NoOperation)
                {
                    at++;
                    continue;
                }

                if (options[at] is LooseSourceRoute or StrictSourceRoute)
                    return true;
                // One whose length makes no sense hides what is behind it.
                if (at + 1 >= options.Length || options[at + 1] < 2)
                    return true;
                at += options[at + 1];
            }

            return false;
        }

        private static void AddHeader(Packet packet, byte protocol, IpAddress source, IpAddress destination, int identification, int fragment)
        {
            var header = packet.Prepend(HeaderBytes);
            header.Clear();
            header[0] = VersionAndLength;
            Be.Write16(header.Slice(LengthAt), packet.Length);
            Be.Write16(header.Slice(IdentificationAt), identification);
            Be.Write16(header.Slice(FragmentAt), fragment);
            header[TimeToLiveAt] = TimeToLive;
            header[ProtocolAt] = protocol;
            source.WriteV4(header.Slice(SourceAt));
            destination.WriteV4(header.Slice(DestinationAt));
            Be.Write16(header.Slice(ChecksumAt), InternetChecksum.Of(header));
        }

        // Its own packets come only through the loopback interface; from a card such a source is made up.
        private bool IsPossibleSource(NetInterface through, IpAddress source)
        {
            if (through.IsLoopback)
                return source.IsLoopback || _state.IsOwn(source);
            return !source.IsLoopback && source.V4 >> 24 != 0 && source.V4 >> 28 < 0xE && !through.IsBroadcast(source) && !_state.IsOwn(source);
        }

        private bool IsForUs(NetInterface through, IpAddress destination) =>
            through.IsLoopback ? destination.IsLoopback || _state.IsOwn(destination) : through.Has(destination);

        private void Deliver(in Datagram datagram)
        {
            if (datagram.Protocol == Icmp4.Protocol)
                _icmp.Receive(datagram);
            else if (_transports.TryGetValue(datagram.Protocol, out var transport))
                transport.Receive(datagram);
            else if (!datagram.IsToMany)
                _icmp.SendError(datagram.Packet, IpFailure.ProtocolUnreachable);
        }

        private bool TryFindWay(IpAddress destination, out NetInterface through, out IpAddress next)
        {
            next = destination;
            through = _state.Loopback;
            if (destination.IsLoopback || _state.IsOwn(destination))
                return true;
            var route = _state.Routes.Find(destination);
            if (route == null)
                return false;
            through = route.Interface;
            next = route.NextFor(destination);
            return !through.IsBroadcast(destination) && !destination.IsMulticast && !destination.IsUnspecified;
        }

        private void Transmit(NetInterface through, Packet packet, IpAddress next)
        {
            if (through.IsLoopback)
                through.Link.Send(packet);
            else if (next == IpAddress.Broadcast4)
                Ethernet.Send(through, packet, Ethernet.Broadcast, Ethernet.Ipv4);
            else
                through.Neighbours4.Send(_state, packet, next);
        }
    }
}
