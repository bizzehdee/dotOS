#nullable enable
using System;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>ICMPv6 (RFC 4443): echoes and errors as <see cref="Icmp4"/>; what is about the cable goes to <see cref="NeighbourDiscovery"/>.</summary>
    internal sealed class Icmp6
    {
        public const byte Protocol = 58;

        private const int HeaderBytes = 8;
        private const int MostQuoted = Ipv6.LeastMtu - Ipv6.HeaderBytes - HeaderBytes;
        private const byte Unreachable = 1;
        private const byte TooBig = 2;
        private const byte TimeExceeded = 3;
        private const byte ParameterProblem = 4;
        private const byte FirstInformation = 128;          // those below are errors
        private const byte Echo = 128;
        private const byte EchoReply = 129;
        private const byte PortCode = 4;
        private const byte ReassemblyCode = 1;
        private const byte UnknownNextCode = 1;
        private const byte UnknownOptionCode = 2;
        private const int ChecksumAt = 2;
        private const int ParameterAt = 4;

        private readonly StackState _state;
        private readonly Ipv6 _ip;
        private readonly byte[] _header = new byte[HeaderBytes];
        private readonly ErrorBudget _budget;

        public Icmp6(StackState state, Ipv6 ip)
        {
            _state = state;
            _ip = ip;
            _budget = new ErrorBudget(state);
        }

        /// <summary>Set once it is made, as it sends through this protocol itself.</summary>
        public NeighbourDiscovery? Neighbours { get; set; }

        public void Receive(in Datagram datagram)
        {
            var message = datagram.Data;
            if (message.Length < HeaderBytes || InternetChecksum.Finish(InternetChecksum.Add(InternetChecksum.OfAddresses(datagram.Source, datagram.Destination, Protocol, message.Length), message)) != 0)
                return;
            switch (message[0])
            {
                case Echo when message[1] == 0 && !datagram.IsToMany && !datagram.Source.IsUnspecified:
                    message.Slice(0, HeaderBytes).CopyTo(_header);
                    _header[0] = EchoReply;
                    Send(datagram.Destination, datagram.Source, message.Slice(HeaderBytes));
                    break;
                case EchoReply when message[1] == 0:
                    _state.Pings.Answered(_state, datagram.Source, message.Slice(HeaderBytes - PingTable.NumberBytes));
                    break;
                case < FirstInformation:
                    PassOn(message);
                    break;
                default:
                    Neighbours?.Receive(datagram);
                    break;
            }
        }

        /// <summary>As <see cref="Icmp4.SendEcho"/>.</summary>
        public bool SendEcho(IpAddress destination, ReadOnlySpan<byte> content)
        {
            if (!_ip.TryFindSource(destination, out var source))
                return false;
            _header[0] = Echo;
            _header[1] = 0;
            content.Slice(0, PingTable.NumberBytes).CopyTo(_header.AsSpan(HeaderBytes - PingTable.NumberBytes));
            return Send(source, destination, content.Slice(PingTable.NumberBytes));
        }

        /// <summary>Tells the sender of a packet why it was not taken, if there were not too many such packets.</summary>
        /// <param name="parameter">Which byte of the packet nobody understood.</param>
        public void SendError(ReadOnlySpan<byte> packet, IpFailure failure, uint parameter = 0)
        {
            var isRead = Ipv6.TryReadQuoted(packet, out var source, out var destination, out var protocol, out var data);
            // An error about an error could go back and forth for ever.
            if (source.IsUnspecified || source.IsMulticast || (isRead && protocol == Protocol && (data.Length == 0 || data[0] < FirstInformation)))
                return;
            if (destination.IsMulticast && (failure != IpFailure.OptionUnknown || !_ip.TryFindSource(source, out destination)))
                return;
            if (!_budget.TrySpend())
                return;
            _header[0] = failure switch
            {
                IpFailure.TimeExceeded => TimeExceeded,
                IpFailure.ProtocolUnreachable or IpFailure.OptionUnknown => ParameterProblem,
                _ => Unreachable,
            };
            _header[1] = failure switch
            {
                IpFailure.TimeExceeded => ReassemblyCode,
                IpFailure.ProtocolUnreachable => UnknownNextCode,
                IpFailure.OptionUnknown => UnknownOptionCode,
                _ => PortCode,
            };
            Be.Write32(_header.AsSpan(ParameterAt), parameter);
            Send(destination, source, packet.Slice(0, Math.Min(packet.Length, MostQuoted)));
        }

        private void PassOn(ReadOnlySpan<byte> message)
        {
            if (!Ipv6.TryReadQuoted(message.Slice(HeaderBytes), out var source, out var destination, out var protocol, out var data) || data.Length < HeaderBytes || !_state.IsOwn(source))
                return;
            var failure = message[0] switch
            {
                TooBig => IpFailure.TooBig,
                TimeExceeded => IpFailure.TimeExceeded,
                ParameterProblem => IpFailure.ProtocolUnreachable,
                _ => message[1] switch
                {
                    0 => IpFailure.NetworkUnreachable,
                    PortCode => IpFailure.PortUnreachable,
                    1 or 5 or 6 => IpFailure.Prohibited,
                    _ => IpFailure.HostUnreachable,
                },
            };
            var mtu = failure == IpFailure.TooBig ? (int)Math.Min(Be.Read32(message.Slice(ParameterAt)), int.MaxValue) : 0;
            var isOurs = protocol != Protocol ? _ip.TransportFor(protocol)?.Failed(source, destination, failure, mtu, data) ?? false
                : data[0] == Echo && _state.Pings.Failed(destination, data.Slice(HeaderBytes - PingTable.NumberBytes), failure);
            if (isOurs && failure == IpFailure.TooBig && _state.Routes.Find(destination) is { } route)
                _ip.Paths.Learn(destination, mtu, _ip.Paths.Find(destination, route.Interface.Mtu6, _state.Now), _state.Now);
        }

        private bool Send(IpAddress source, IpAddress destination, ReadOnlySpan<byte> rest)
        {
            Be.Write16(_header.AsSpan(ChecksumAt), 0);
            var sum = InternetChecksum.Add(InternetChecksum.OfAddresses(source, destination, Protocol, HeaderBytes + rest.Length), _header);
            Be.Write16(_header.AsSpan(ChecksumAt), InternetChecksum.Finish(InternetChecksum.Add(sum, rest)));
            return _ip.Send(Protocol, source, destination, _header, rest);
        }
    }
}
