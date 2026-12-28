#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>Who gets what arrives at a port.</summary>
    internal interface IUdpReceiver
    {
        void Receive(in Datagram datagram, ushort sourcePort, ReadOnlySpan<byte> data);
    }

    /// <summary>UDP (RFC 768).</summary>
    internal sealed class Udp : ITransport
    {
        public const byte Protocol = 17;
        public const int MostData = 65507;

        private const int HeaderBytes = 8;
        private const int DestinationAt = 2;
        private const int LengthAt = 4;
        private const int ChecksumAt = 6;
        private const int MostPorts = 128;
        private const int FirstRandomPort = 49152;
        private const int RandomPorts = 65536 - FirstRandomPort;

        private readonly StackState _state;
        private readonly Ip _ip;
        private readonly byte[] _header = new byte[HeaderBytes];
        private readonly List<Port> _ports = new List<Port>();

        public Udp(StackState state, Ip ip)
        {
            _state = state;
            _ip = ip;
        }

        /// <summary>Takes a port of this machine's own protocols, for one interface; those also get what is for everybody.</summary>
        public void Take(NetInterface through, ushort number, IUdpReceiver receiver) => _ports.Add(new Port(number, default, through, receiver));

        /// <param name="address">One of this machine's; unspecified for all.</param>
        /// <param name="number">0 for one that a stranger cannot guess (RFC 6056).</param>
        /// <returns><see cref="Status.AlreadyExists"/> when another has the port, <see cref="Status.QuotaExceeded"/> when there are too many.</returns>
        public Status Open(IpAddress address, ref ushort number, IUdpReceiver receiver)
        {
            if (!address.IsUnspecified && !address.IsLoopback && !_state.IsOwn(address))
                return Status.NotFound;
            if (_ports.Count >= MostPorts)
                return Status.QuotaExceeded;
            if (number != 0 && IsTaken(number))
                return Status.AlreadyExists;
            while (number == 0)
            {
                var chosen = (ushort)(FirstRandomPort + (int)(_state.Random() % RandomPorts));
                number = IsTaken(chosen) ? (ushort)0 : chosen;
            }

            _ports.Add(new Port(number, address, null, receiver));
            return Status.Ok;
        }

        public void Close(IUdpReceiver receiver) => _ports.RemoveAll(port => port.Receiver == receiver);

        /// <summary><see cref="Status.NotFound"/> when there is no way there.</summary>
        /// <param name="source">Unspecified for the one that this machine has towards the destination.</param>
        public Status Send(IpAddress source, ushort sourcePort, IpAddress destination, ushort destinationPort, ReadOnlySpan<byte> data)
        {
            if (data.Length > MostData || destinationPort == 0)
                return Status.InvalidArgument;
            if (source.IsUnspecified && !_ip.TryFindSource(destination, out source))
                return Status.NotFound;
            WriteHeader(source, sourcePort, destination, destinationPort, data);
            return _ip.Send(Protocol, source, destination, _header, data) ? Status.Ok : Status.NotFound;
        }

        public void SendToEverybody(NetInterface through, IpAddress source, ushort sourcePort, ushort destinationPort, ReadOnlySpan<byte> data)
        {
            WriteHeader(source, sourcePort, IpAddress.Broadcast4, destinationPort, data);
            _ip.V4.SendToEverybody(through, Protocol, source, _header, data);
        }

        public void Receive(in Datagram datagram)
        {
            var bytes = datagram.Data;
            if (bytes.Length < HeaderBytes)
                return;
            var length = Be.Read16(bytes.Slice(LengthAt));
            if (length < HeaderBytes || length > bytes.Length)
                return;
            bytes = bytes.Slice(0, length);
            // 0: the sender made none, which only IPv4 allows.
            var hasNone = Be.Read16(bytes.Slice(ChecksumAt)) == 0;
            if (hasNone && !datagram.Source.IsV4)
                return;
            if (!datagram.IsChecksumGood && !hasNone
                && InternetChecksum.Finish(InternetChecksum.Add(InternetChecksum.OfAddresses(datagram.Source, datagram.Destination, Protocol, length), bytes)) != 0)
                return;
            var receiver = Find(datagram, Be.Read16(bytes.Slice(DestinationAt)));
            if (receiver != null)
                receiver.Receive(datagram, Be.Read16(bytes), bytes.Slice(HeaderBytes));
            else if (!datagram.IsToMany)
                _ip.SendError(datagram, IpFailure.PortUnreachable);
        }

        /// <summary>Nothing depends on it: who needs an answer waits for one.</summary>
        public bool Failed(IpAddress source, IpAddress destination, IpFailure failure, int mtu, ReadOnlySpan<byte> data) => IsTaken(Be.Read16(data));

        private bool IsTaken(ushort number) => _ports.Exists(port => port.Number == number);

        private IUdpReceiver? Find(in Datagram datagram, ushort number)
        {
            for (var i = 0; i < _ports.Count; i++)
            {
                var port = _ports[i];
                if (port.Number == number && (port.Interface != null ? port.Interface == datagram.Interface
                    : !datagram.IsToMany && (port.Address.IsUnspecified || port.Address == datagram.Destination)))
                    return port.Receiver;
            }

            return null;
        }

        private void WriteHeader(IpAddress source, ushort sourcePort, IpAddress destination, ushort destinationPort, ReadOnlySpan<byte> data)
        {
            var length = HeaderBytes + data.Length;
            var header = _header.AsSpan();
            Be.Write16(header, sourcePort);
            Be.Write16(header.Slice(DestinationAt), destinationPort);
            Be.Write16(header.Slice(LengthAt), length);
            Be.Write16(header.Slice(ChecksumAt), 0);
            var sum = InternetChecksum.Add(InternetChecksum.OfAddresses(source, destination, Protocol, length), header);
            var checksum = InternetChecksum.Finish(InternetChecksum.Add(sum, data));
            Be.Write16(header.Slice(ChecksumAt), checksum == 0 ? 0xFFFF : checksum);        // 0 would say that there is none
        }

        private sealed class Port
        {
            public Port(ushort number, IpAddress address, NetInterface? through, IUdpReceiver receiver)
            {
                Number = number;
                Address = address;
                Interface = through;
                Receiver = receiver;
            }

            public ushort Number { get; }

            public IpAddress Address { get; }

            /// <summary>Null when it is for all.</summary>
            public NetInterface? Interface { get; }

            public IUdpReceiver Receiver { get; }
        }
    }
}
