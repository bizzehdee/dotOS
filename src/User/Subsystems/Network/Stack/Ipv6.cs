#nullable enable
using System;
using System.Collections.Generic;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>
    /// IPv6 (RFC 8200). This machine is no router, and takes a packet only on the interface that has its address. Packets that are to be
    /// routed on by it are dropped.
    /// </summary>
    internal sealed class Ipv6
    {
        public const int HeaderBytes = 40;
        public const int LeastMtu = 1280;
        public const byte HopLimit = 64;

        private const int LengthAt = 4;
        private const int NextAt = 6;
        private const int HopLimitAt = 7;
        private const int SourceAt = 8;
        private const int DestinationAt = 24;
        private const int MostData = 65535;
        private const int MostExtensions = 8;
        private const int ExtensionUnit = 8;
        private const byte HopByHop = 0;
        private const byte Routing = 43;
        private const byte Fragment = 44;
        private const byte NoNext = 59;
        private const byte DestinationOptions = 60;
        private const int FragmentHeaderBytes = 8;
        private const int SegmentsLeftAt = 3;
        private const byte Pad1 = 0;

        private readonly StackState _state;
        private readonly Reassembly _fragments = new Reassembly();
        private readonly Dictionary<byte, ITransport> _transports = new Dictionary<byte, ITransport>();
        private readonly byte[] _fragmentHeader = new byte[HeaderBytes];

        public Ipv6(StackState state)
        {
            _state = state;
            Icmp = new Icmp6(state, this);
        }

        public Icmp6 Icmp { get; }

        public PathMtus Paths { get; } = new PathMtus();

        public void Register(byte protocol, ITransport transport) => _transports[protocol] = transport;

        public ITransport? TransportFor(byte protocol) => _transports.TryGetValue(protocol, out var transport) ? transport : null;

        /// <param name="hardwareSource">Whose card sent the frame; 0 on the loopback interface.</param>
        public void Receive(NetInterface through, ReadOnlySpan<byte> bytes, ulong hardwareSource, bool isGroupFrame, bool isChecksumGood)
        {
            if (bytes.Length < HeaderBytes || bytes[0] >> 4 != 6 || HeaderBytes + Be.Read16(bytes.Slice(LengthAt)) > bytes.Length)
                return;
            bytes = bytes.Slice(0, HeaderBytes + Be.Read16(bytes.Slice(LengthAt)));
            var datagram = new Datagram
            {
                Interface = through,
                Source = IpAddress.ReadV6(bytes.Slice(SourceAt)),
                Destination = IpAddress.ReadV6(bytes.Slice(DestinationAt)),
                Protocol = bytes[NextAt],
                HopLimit = bytes[HopLimitAt],
                HardwareSource = hardwareSource,
                IsChecksumGood = isChecksumGood,
                Packet = bytes,
                Data = bytes.Slice(HeaderBytes),
            };
            datagram.IsToMany = datagram.Destination.IsMulticast;
            // What went to everybody by its frame but to this machine by its address gets past the protection of a network.
            if (!IsPossibleSource(through, datagram.Source) || !IsForUs(through, datagram.Destination) || (isGroupFrame && !datagram.IsToMany))
                return;
            Unwrap(datagram, isWhole: false);
        }

        /// <summary>The address that this machine has towards another (RFC 6724 §5); false when there is no way to it.</summary>
        public bool TryFindSource(IpAddress destination, out IpAddress source)
        {
            source = destination;
            if (destination.IsLoopback || _state.IsOwn(destination))
                return true;
            var route = _state.Routes.Find(destination);
            return route != null && SourceChoice.TryChoose(route.Interface, destination, out source);
        }

        /// <summary>As <see cref="Ip.Send"/>.</summary>
        public bool Send(byte protocol, IpAddress source, IpAddress destination, ReadOnlySpan<byte> start, ReadOnlySpan<byte> rest)
        {
            if (start.Length + rest.Length > MostData || destination.IsMulticast || destination.IsUnspecified)
                return false;
            if (!TryFindWay(destination, out var through, out var next))
                return false;
            SendParts(through, next, protocol, source, destination, start, rest);
            return true;
        }

        /// <summary>Sends a packet that is not too long.</summary>
        public void SendWhole(NetInterface through, IpAddress next, byte protocol, IpAddress source, IpAddress destination, Packet packet)
        {
            AddHeader(packet, protocol, HopLimit, source, destination);
            Transmit(through, packet, next);
        }

        /// <summary>The longest packet that is known to get to a machine; 0 when there is no way.</summary>
        public int MtuTo(IpAddress destination)
        {
            return TryFindWay(destination, out var through, out _) ? MtuTo(destination, through) : 0;
        }

        public int MtuTo(IpAddress destination, NetInterface through) => through.IsLoopback ? through.Mtu6 : Paths.Find(destination, through.Mtu6, _state.Now);

        /// <summary>Sends to a station on an interface's cable, or to a group there, whatever the routes are.</summary>
        /// <param name="hardware">The station's, as it may not be in the cache, or as another; 0 for a group.</param>
        public void SendOnCable(NetInterface through, byte protocol, byte hopLimit, IpAddress source, IpAddress destination, ulong hardware, ReadOnlySpan<byte> data)
        {
            var packet = _state.Packets.Take();
            if (packet == null)
                return;
            packet.Append(data);
            AddHeader(packet, protocol, hopLimit, source, destination);
            Ethernet.Send(through, packet, hardware == 0 ? Ethernet.GroupOf(destination) : hardware, Ethernet.Ipv6);
        }

        public void Tick()
        {
            for (var packet = _fragments.FindExpired(_state.Now); packet != null; packet = _fragments.FindExpired(_state.Now))
            {
                if (packet.First.Length != 0 && !packet.IsToMany)
                    Icmp.SendError(packet.First, IpFailure.TimeExceeded);
                _fragments.Remove(packet);
            }
        }

        public ulong NextDeadline() => _fragments.NextDeadline();

        public void Forget(NetInterface through) => _fragments.RemoveAll(through);

        /// <summary>
        /// Finds what is behind the headers of a packet, whole or as an error quotes it; <paramref name="data"/> is as much as is there. False when it
        /// is not the packet's beginning, or that cannot be told.
        /// </summary>
        public static bool TryReadQuoted(ReadOnlySpan<byte> bytes, out IpAddress source, out IpAddress destination, out byte protocol, out ReadOnlySpan<byte> data)
        {
            source = default;
            destination = default;
            protocol = 0;
            data = default;
            if (bytes.Length < HeaderBytes || bytes[0] >> 4 != 6)
                return false;
            source = IpAddress.ReadV6(bytes.Slice(SourceAt));
            destination = IpAddress.ReadV6(bytes.Slice(DestinationAt));
            protocol = bytes[NextAt];
            data = bytes.Slice(HeaderBytes);
            for (var i = 0; i < MostExtensions; i++)
            {
                if (protocol is not (HopByHop or Routing or Fragment or DestinationOptions))
                    return true;
                if (data.Length < ExtensionUnit || (protocol == Fragment && Be.Read16(data.Slice(2)) >> 3 != 0))
                    return false;
                var length = protocol == Fragment ? FragmentHeaderBytes : (data[1] + 1) * ExtensionUnit;
                if (length > data.Length)
                    return false;
                protocol = data[0];
                data = data.Slice(length);
            }

            return false;
        }

        private static bool IsForUs(NetInterface through, IpAddress destination) =>
            destination.IsMulticast ? !through.IsLoopback && through.ListensTo(destination) : through.Has(destination) || (through.IsLoopback && destination.IsLoopback);

        // Its own packets come only through the loopback interface; from a card such a source is made up.
        private bool IsPossibleSource(NetInterface through, IpAddress source)
        {
            if (source.IsMulticast || source.IsV4)
                return false;
            return through.IsLoopback || (!source.IsLoopback && !_state.IsOwn(source));
        }

        // Goes through the headers in front of the data. A packet put together from fragments can have some more of them.
        private void Unwrap(Datagram datagram, bool isWhole)
        {
            for (var i = 0; ; i++)
            {
                var isFirst = i == 0 && !isWhole;
                var data = datagram.Data;
                var isExtension = datagram.Protocol is HopByHop or Routing or Fragment or DestinationOptions;
                if (!isExtension)
                    break;
                if (i == MostExtensions || data.Length < ExtensionUnit || (datagram.Protocol == HopByHop && !isFirst))
                    return;
                if (datagram.Protocol == Fragment)
                {
                    // Fragments of a fragment have no good reason.
                    if (!isWhole)
                        TakeFragment(datagram);
                    return;
                }

                var length = (data[1] + 1) * ExtensionUnit;
                if (length > data.Length || (datagram.Protocol == Routing ? data[SegmentsLeftAt] != 0 : !AreOptionsKnown(datagram, data.Slice(2, length - 2))))
                    return;
                datagram.Protocol = data[0];
                datagram.Data = data.Slice(length);
            }

            Deliver(datagram);
        }

        // Whether the packet may go on in spite of options that nobody here knows (RFC 8200 §4.2).
        private bool AreOptionsKnown(in Datagram datagram, ReadOnlySpan<byte> options)
        {
            var at = 0;
            while (at < options.Length)
            {
                if (options[at] == Pad1)
                {
                    at++;
                    continue;
                }

                if (at + 1 >= options.Length || options[at + 1] > options.Length - at - 2)
                    return false;
                var action = options[at] >> 6;
                if (action != 0)
                {
                    if (action == 2 || (action == 3 && !datagram.IsToMany))
                        Icmp.SendError(datagram.Packet, IpFailure.OptionUnknown, (uint)(datagram.Packet.Length - datagram.Data.Length + 2 + at));
                    return false;
                }

                at += 2 + options[at + 1];
            }

            return true;
        }

        private void TakeFragment(Datagram datagram)
        {
            var next = datagram.Data[0];
            var field = Be.Read16(datagram.Data.Slice(2));
            var offset = field & ~7;
            var isLast = (field & 1) == 0;
            var identification = Be.Read32(datagram.Data.Slice(4));
            var data = datagram.Data.Slice(FragmentHeaderBytes);
            if (offset == 0 && isLast)
            {
                // Whole by itself, and nothing to do with others of the same number (RFC 6946).
                datagram.Protocol = next;
                datagram.Data = data;
                Unwrap(datagram, isWhole: true);
                return;
            }

            if (!isLast && data.Length % 8 != 0)
                return;
            // As if there had been no header but the first.
            datagram.Packet.Slice(0, HeaderBytes).CopyTo(_fragmentHeader);
            _fragmentHeader[NextAt] = next;
            var key = new FragmentKey(datagram.Interface, datagram.Source, datagram.Destination, identification, Fragment);
            var whole = _fragments.Add(key, datagram.IsToMany, _state.Now, _fragmentHeader, data, offset, isLast);
            if (whole == null)
                return;
            datagram.IsChecksumGood = false;                // the card saw only parts
            datagram.Packet = whole.Packet;
            datagram.Protocol = whole.Packet[NextAt];
            datagram.Data = whole.Data;
            Unwrap(datagram, isWhole: true);
            _fragments.Remove(whole);
        }

        private void Deliver(in Datagram datagram)
        {
            if (datagram.Protocol == Icmp6.Protocol)
            {
                Icmp.Receive(datagram);
                return;
            }

            if (datagram.Source.IsUnspecified || datagram.Protocol == NoNext)
                return;
            if (_transports.TryGetValue(datagram.Protocol, out var transport))
                transport.Receive(datagram);
            else if (!datagram.IsToMany)
                Icmp.SendError(datagram.Packet, IpFailure.ProtocolUnreachable, NextHeaderPlace(datagram.Packet, datagram.Protocol));
        }

        // Where the unknown number is, for the error about it.
        private static uint NextHeaderPlace(ReadOnlySpan<byte> packet, byte protocol)
        {
            var place = NextAt;
            var at = HeaderBytes;
            while (packet[place] != protocol && at + ExtensionUnit <= packet.Length)
            {
                var length = packet[place] == Fragment ? FragmentHeaderBytes : (packet[at + 1] + 1) * ExtensionUnit;
                place = at;
                at += length;
            }

            return (uint)place;
        }

        private void SendParts(NetInterface through, IpAddress next, byte protocol, IpAddress source, IpAddress destination, ReadOnlySpan<byte> start, ReadOnlySpan<byte> rest)
        {
            var total = start.Length + rest.Length;
            var most = Paths.Find(destination, through.Mtu6, _state.Now) - HeaderBytes;
            var isWhole = total <= most;
            if (!isWhole)
                most = (most - FragmentHeaderBytes) & ~7;
            var identification = isWhole ? 0 : (uint)_state.Random();
            var offset = 0;
            do
            {
                var packet = _state.Packets.Take();
                if (packet == null)
                    return;
                var length = Math.Min(most, total - offset);
                packet.AppendPart(start, rest, offset, length);
                if (!isWhole)
                {
                    var header = packet.Prepend(FragmentHeaderBytes);
                    header[0] = protocol;
                    header[1] = 0;
                    Be.Write16(header.Slice(2), offset | (offset + length == total ? 0 : 1));
                    Be.Write32(header.Slice(4), identification);
                }

                AddHeader(packet, isWhole ? protocol : Fragment, HopLimit, source, destination);
                Transmit(through, packet, next);
                offset += length;
            }
            while (offset < total);
        }

        /// <summary>The interface towards a machine, and who takes packets for it there.</summary>
        public bool TryFindWay(IpAddress destination, out NetInterface through, out IpAddress next)
        {
            through = _state.Loopback;
            next = destination;
            if (destination.IsLoopback || _state.IsOwn(destination))
                return true;
            var route = _state.Routes.Find(destination);
            if (route == null)
                return false;
            through = route.Interface;
            next = route.NextFor(destination);
            return true;
        }

        private static void AddHeader(Packet packet, byte next, byte hopLimit, IpAddress source, IpAddress destination)
        {
            var length = packet.Length;
            var header = packet.Prepend(HeaderBytes);
            header.Clear();
            header[0] = 6 << 4;
            Be.Write16(header.Slice(LengthAt), length);
            header[NextAt] = next;
            header[HopLimitAt] = hopLimit;
            source.WriteV6(header.Slice(SourceAt));
            destination.WriteV6(header.Slice(DestinationAt));
        }

        private void Transmit(NetInterface through, Packet packet, IpAddress next)
        {
            if (through.IsLoopback)
                through.Link.Send(packet);
            else
                through.Neighbours6.Send(_state, packet, next);
        }
    }
}
