#nullable enable
using System;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>
    /// ICMP (RFC 792, RFC 1122 §3.2.2): answers echoes, says why a packet was not taken, and passes on what others say. Redirects are not
    /// followed, as anybody on the cable could send all traffic their way with one. Questions about time and masks are not answered.
    /// </summary>
    internal sealed class Icmp4
    {
        public const byte Protocol = 1;

        private const int HeaderBytes = 8;
        private const int MostQuoted = 548;                 // the error is then 576 bytes, which passes everywhere
        private const byte EchoReply = 0;
        private const byte Unreachable = 3;
        private const byte Echo = 8;
        private const byte TimeExceeded = 11;
        private const byte ReassemblyCode = 1;
        private const byte ProtocolCode = 2;
        private const byte PortCode = 3;
        private const byte TooBigCode = 4;
        private const int ChecksumAt = 2;
        private const int MtuAt = 6;

        private readonly StackState _state;
        private readonly Ipv4 _ip;
        private readonly byte[] _header = new byte[HeaderBytes];
        private readonly ErrorBudget _budget;

        public Icmp4(StackState state, Ipv4 ip)
        {
            _state = state;
            _ip = ip;
            _budget = new ErrorBudget(state);
        }

        public void Receive(in Datagram datagram)
        {
            var message = datagram.Data;
            if (message.Length < HeaderBytes || InternetChecksum.Of(message) != 0)
                return;
            switch (message[0])
            {
                case Echo when message[1] == 0 && !datagram.IsToMany:
                    message.Slice(0, HeaderBytes).CopyTo(_header);
                    _header[0] = EchoReply;
                    Send(datagram.Destination, datagram.Source, message.Slice(HeaderBytes));
                    break;
                case EchoReply when message[1] == 0:
                    _state.Pings.Answered(_state, datagram.Source, message.Slice(HeaderBytes - PingTable.NumberBytes));
                    break;
                case Unreachable:
                    PassOn(FailureOf(message[1]), Be.Read16(message.Slice(MtuAt)), message.Slice(HeaderBytes));
                    break;
                case TimeExceeded:
                    PassOn(IpFailure.TimeExceeded, 0, message.Slice(HeaderBytes));
                    break;
            }
        }

        /// <summary>Asks for an echo of <paramref name="content"/>, which begins with what <see cref="PingTable"/> knows it by.</summary>
        public bool SendEcho(IpAddress destination, ReadOnlySpan<byte> content)
        {
            if (!_ip.TryFindSource(destination, out var source))
                return false;
            _header[0] = Echo;
            content.Slice(0, PingTable.NumberBytes).CopyTo(_header.AsSpan(HeaderBytes - PingTable.NumberBytes));
            return Send(source, destination, content.Slice(PingTable.NumberBytes));
        }

        /// <summary>Tells the sender of a packet to this machine alone why it was not taken, if there were not too many such packets.</summary>
        public void SendError(ReadOnlySpan<byte> packet, IpFailure failure)
        {
            if (!Ipv4.TryReadQuoted(packet, out var source, out var destination, out var protocol, out var data) || !_budget.TrySpend())
                return;
            // An error about an error could go back and forth for ever.
            if (protocol == Protocol && (data.Length == 0 || data[0] is not (Echo or EchoReply)))
                return;
            _header.AsSpan().Clear();
            _header[0] = failure == IpFailure.TimeExceeded ? TimeExceeded : Unreachable;
            _header[1] = failure switch
            {
                IpFailure.TimeExceeded => ReassemblyCode,
                IpFailure.ProtocolUnreachable => ProtocolCode,
                _ => PortCode,
            };
            Send(destination, source, packet.Slice(0, Math.Min(packet.Length, MostQuoted)));
        }

        private static IpFailure FailureOf(byte code) => code switch
        {
            0 or 6 or 11 => IpFailure.NetworkUnreachable,
            ProtocolCode => IpFailure.ProtocolUnreachable,
            PortCode => IpFailure.PortUnreachable,
            TooBigCode => IpFailure.TooBig,
            9 or 10 or 13 => IpFailure.Prohibited,
            _ => IpFailure.HostUnreachable,
        };

        private void PassOn(IpFailure failure, int mtu, ReadOnlySpan<byte> quoted)
        {
            if (!Ipv4.TryReadQuoted(quoted, out var source, out var destination, out var protocol, out var data) || data.Length < HeaderBytes || !_state.IsOwn(source))
                return;
            if (protocol != Protocol)
                _ip.TransportFor(protocol)?.Failed(source, destination, failure, failure == IpFailure.TooBig ? mtu : 0, data);
            else if (data[0] == Echo)
                _state.Pings.Failed(destination, data.Slice(HeaderBytes - PingTable.NumberBytes), failure);
        }

        private bool Send(IpAddress source, IpAddress destination, ReadOnlySpan<byte> rest)
        {
            Be.Write16(_header.AsSpan(ChecksumAt), 0);
            Be.Write16(_header.AsSpan(ChecksumAt), InternetChecksum.Finish(InternetChecksum.Add(InternetChecksum.Add(0, _header), rest)));
            return _ip.Send(Protocol, source, destination, _header, rest);
        }
    }
}
