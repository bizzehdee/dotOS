#nullable enable
using System;
using System.Collections.Generic;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>
    /// Neighbour discovery (RFC 4861) for IPv6 over Ethernet: who has an address, who is a router, and which groups this machine listens to
    /// (<see cref="GroupReports"/>). Only what never passed a router is taken. Redirects are not followed.
    /// </summary>
    internal sealed class NeighbourDiscovery : INeighbourQuery
    {
        public const byte NeverForwarded = 255;             // the hop limit that no router lets through

        public const byte RouterSolicitation = 133;

        private const byte RouterAdvertisement = 134;
        private const byte Solicitation = 135;
        private const byte Advertisement = 136;
        private const int TargetAt = 8;
        private const int OptionsAt = 24;
        private const int LinkOptionBytes = 8;
        private const byte SourceLink = 1;
        private const byte TargetLink = 2;
        private const byte Solicited = 0x40;
        private const byte Override = 0x20;
        private const int ChecksumAt = 2;

        private readonly StackState _state;
        private readonly Ipv6 _ip;
        private readonly List<Ipv6Configuration> _configurations;
        private readonly byte[] _message = new byte[OptionsAt + LinkOptionBytes];

        /// <param name="configurations">Those of all interfaces; the stack adds and removes them.</param>
        public NeighbourDiscovery(StackState state, Ipv6 ip, List<Ipv6Configuration> configurations)
        {
            _state = state;
            _ip = ip;
            _configurations = configurations;
        }

        public void Receive(in Datagram datagram)
        {
            var message = datagram.Data;
            var through = datagram.Interface;
            if (through.IsLoopback)
                return;
            if (message[0] == GroupReports.Query)
            {
                Find(through)?.Groups.Asked(datagram);
                return;
            }

            if (datagram.HopLimit != NeverForwarded || message[1] != 0 || !Ethernet.IsStation(datagram.HardwareSource) || datagram.HardwareSource == through.HardwareAddress)
                return;
            switch (message[0])
            {
                case RouterAdvertisement when datagram.Source.IsLinkLocal:
                    Find(through)?.Receive(datagram);
                    break;
                case Solicitation when TryReadTarget(message, SourceLink, out var target, out var link) && IsBelievable(link, datagram):
                    Solicit(datagram, target, link);
                    break;
                case Advertisement when TryReadTarget(message, TargetLink, out var target, out var link) && IsBelievable(link, datagram) && !datagram.Source.IsUnspecified:
                    if (Find(through) is { } configuration && configuration.IsTrying(target))
                        configuration.IsTaken(target);
                    else if ((message[4] & Solicited) != 0 && !datagram.IsToMany)
                        through.Neighbours6.Answered(_state, target, datagram.HardwareSource);
                    break;
            }
        }

        public void Ask(NetInterface through, IpAddress address, ulong hardwareAddress)
        {
            if (!SourceChoice.TryChoose(through, address, out var source) && !SourceChoice.TryChoose(through, IpAddress.AllNodes, out source))
                return;
            var to = hardwareAddress == 0 ? address.SolicitedNode : address;
            Send(through, Solicitation, 0, source, to, hardwareAddress, address, SourceLink);
        }

        /// <summary>Asks whether anybody has an address that this machine is to get, without saying so.</summary>
        public void Probe(NetInterface through, IpAddress address) =>
            Send(through, Solicitation, 0, IpAddress.Any6, address.SolicitedNode, 0, address, 0);

        /// <summary>Fills in the checksum of a message and sends it to those on the cable.</summary>
        /// <param name="hardware">The station it goes to; 0 for a group.</param>
        public static void Send(Ipv6 ip, NetInterface through, IpAddress source, IpAddress destination, ulong hardware, Span<byte> message)
        {
            Be.Write16(message.Slice(ChecksumAt), 0);
            var sum = InternetChecksum.OfAddresses(source, destination, Icmp6.Protocol, message.Length);
            Be.Write16(message.Slice(ChecksumAt), InternetChecksum.Finish(InternetChecksum.Add(sum, message)));
            ip.SendOnCable(through, Icmp6.Protocol, NeverForwarded, source, destination, hardware, message);
        }

        private Ipv6Configuration? Find(NetInterface through) => _configurations.Find(one => one.Interface == through);

        // Whoever names another card as the sender than the frame does has nothing good in mind.
        private static bool IsBelievable(ulong link, in Datagram datagram) => link == 0 || link == datagram.HardwareSource;

        private void Solicit(in Datagram datagram, IpAddress target, ulong link)
        {
            var through = datagram.Interface;
            var isProbe = datagram.Source.IsUnspecified;
            if (isProbe && (link != 0 || !datagram.IsToMany))
                return;
            if (isProbe && Find(through) is { } configuration && configuration.IsTrying(target))
            {
                configuration.IsTaken(target);              // two that want it: neither gets it
                return;
            }

            if (!through.Has(target))
                return;
            if (!isProbe && link != 0)
                through.Neighbours6.Heard(_state, datagram.Source, link, isNew: true);
            Send(through, Advertisement, (byte)(isProbe ? Override : Override | Solicited), target, isProbe ? IpAddress.AllNodes : datagram.Source, isProbe ? 0 : datagram.HardwareSource, target, TargetLink);
        }

        // False when the message is not well-formed; `link` is 0 without that option.
        private static bool TryReadTarget(ReadOnlySpan<byte> message, byte option, out IpAddress target, out ulong link)
        {
            target = default;
            link = 0;
            if (message.Length < OptionsAt)
                return false;
            target = IpAddress.ReadV6(message.Slice(TargetAt));
            var options = new NeighbourOptions(message.Slice(OptionsAt));
            while (options.TryNext(out var kind, out var value))
            {
                if (kind == option)
                    link = Ethernet.ReadAddress(value);
            }

            return options.IsWellFormed && !target.IsMulticast && !target.IsUnspecified && !target.IsV4 && !target.IsLoopback;
        }

        private void Send(NetInterface through, byte type, byte flags, IpAddress source, IpAddress destination, ulong hardware, IpAddress target, byte linkOption)
        {
            var message = _message.AsSpan(0, linkOption == 0 ? OptionsAt : _message.Length);
            message.Clear();
            message[0] = type;
            message[4] = flags;
            target.WriteV6(message.Slice(TargetAt));
            if (linkOption != 0)
            {
                message[OptionsAt] = linkOption;
                message[OptionsAt + 1] = 1;
                Ethernet.WriteAddress(message.Slice(OptionsAt + 2), through.HardwareAddress);
            }

            Send(_ip, through, source, destination, hardware, message);
        }
    }

    /// <summary>Goes through the options of a message of neighbour discovery, which anybody on the cable can have written.</summary>
    internal ref struct NeighbourOptions
    {
        private const int Unit = 8;

        private ReadOnlySpan<byte> _rest;

        public NeighbourOptions(ReadOnlySpan<byte> options)
        {
            _rest = options;
            IsWellFormed = true;
        }

        /// <summary>False once one had no length, or one that does not fit: then nothing of the message counts.</summary>
        public bool IsWellFormed { get; private set; }

        /// <param name="value">What is behind its kind and length: 6 bytes at least.</param>
        public bool TryNext(out byte kind, out ReadOnlySpan<byte> value)
        {
            kind = 0;
            value = default;
            if (_rest.Length == 0)
                return false;
            var length = _rest.Length < Unit ? 0 : _rest[1] * Unit;
            if (length == 0 || length > _rest.Length)
            {
                IsWellFormed = false;
                return false;
            }

            kind = _rest[0];
            value = _rest.Slice(2, length - 2);
            _rest = _rest.Slice(length);
            return true;
        }
    }
}
