#nullable enable
using System;
using System.Collections.Generic;

namespace DotKernel.NetworkSubsystem
{
    internal enum DhcpKind : byte
    {
        None = 0,
        Discover = 1,
        Offer = 2,
        Request = 3,
        Decline = 4,
        Ack = 5,
        Nak = 6,
        Release = 7,
    }

    /// <summary>The messages of DHCP (RFC 2131 §2, RFC 2132).</summary>
    internal static class DhcpMessage
    {
        public const int Bytes = 300;                       // as BOOTP had them; some servers drop shorter ones

        private const byte FromClient = 1;
        private const byte FromServer = 2;
        private const byte EthernetHardware = 1;
        private const int TransactionAt = 4;
        private const int FlagsAt = 10;
        private const int ClientAt = 12;
        private const int YoursAt = 16;
        private const int HardwareAt = 28;
        private const int ServerNameAt = 44;
        private const int FileAt = 108;
        private const int CookieAt = 236;
        private const int OptionsAt = 240;
        private const uint Cookie = 0x63825363;
        private const int AnswerToAll = 0x8000;

        private const byte Pad = 0;
        private const byte SubnetMask = 1;
        private const byte Router = 3;
        private const byte NameServers = 6;
        private const byte TimeServers = 42;
        private const byte RequestedAddress = 50;
        private const byte LeaseTime = 51;
        private const byte Overload = 52;
        private const byte MessageType = 53;
        private const byte ServerIdentifier = 54;
        private const byte ParameterList = 55;
        private const byte RenewalTime = 58;
        private const byte RebindingTime = 59;
        private const byte End = 255;

        /// <summary>Fills in a message to a server. It has nothing that names this machine but its card's address.</summary>
        /// <param name="own">The address that this machine uses already; without one the answer has to go to everybody.</param>
        /// <param name="requested">Unspecified to leave it out, as <paramref name="server"/>.</param>
        public static void Write(Span<byte> to, DhcpKind kind, uint transaction, ulong hardwareAddress, IpAddress own, IpAddress requested, IpAddress server)
        {
            to.Clear();
            to[0] = FromClient;
            to[1] = EthernetHardware;
            to[2] = Ethernet.AddressBytes;
            Be.Write32(to.Slice(TransactionAt), transaction);
            Be.Write16(to.Slice(FlagsAt), own.IsUnspecified && kind is DhcpKind.Discover or DhcpKind.Request ? AnswerToAll : 0);
            own.WriteV4(to.Slice(ClientAt));
            Ethernet.WriteAddress(to.Slice(HardwareAt), hardwareAddress);
            Be.Write32(to.Slice(CookieAt), Cookie);
            var at = OptionsAt;
            to[at++] = MessageType;
            to[at++] = 1;
            to[at++] = (byte)kind;
            if (!requested.IsUnspecified)
                at = WriteAddress(to, at, RequestedAddress, requested);
            if (!server.IsUnspecified)
                at = WriteAddress(to, at, ServerIdentifier, server);
            if (kind is DhcpKind.Discover or DhcpKind.Request)
            {
                to[at++] = ParameterList;
                to[at++] = 6;
                to[at++] = SubnetMask;
                to[at++] = Router;
                to[at++] = NameServers;
                to[at++] = TimeServers;
                to[at++] = RenewalTime;
                to[at++] = RebindingTime;
            }

            to[at] = End;
        }

        /// <summary>Reads an answer; <see cref="DhcpKind.None"/> when it is none, or not to this machine's question.</summary>
        public static DhcpKind Read(ReadOnlySpan<byte> from, uint transaction, ulong hardwareAddress, out DhcpOffer offer)
        {
            offer = default;
            if (from.Length < OptionsAt || from[0] != FromServer || from[1] != EthernetHardware || from[2] != Ethernet.AddressBytes || Be.Read32(from.Slice(TransactionAt)) != transaction
                || Ethernet.ReadAddress(from.Slice(HardwareAt)) != hardwareAddress || Be.Read32(from.Slice(CookieAt)) != Cookie)
                return DhcpKind.None;
            offer.Address = IpAddress.ReadV4(from.Slice(YoursAt));
            offer.Gateway = offer.Server = IpAddress.Any4;
            offer.PrefixLength = -1;
            var kind = DhcpKind.None;
            byte overload = 0;
            if (!ReadOptions(from.Slice(OptionsAt), ref offer, ref kind, ref overload))
                return DhcpKind.None;
            // Options can go on where names would be; these say no more of that.
            byte ignored = 0;
            if (((overload & 1) != 0 && !ReadOptions(from.Slice(FileAt, CookieAt - FileAt), ref offer, ref kind, ref ignored))
                || ((overload & 2) != 0 && !ReadOptions(from.Slice(ServerNameAt, FileAt - ServerNameAt), ref offer, ref kind, ref ignored)))
                return DhcpKind.None;
            return kind;
        }

        private static int WriteAddress(Span<byte> to, int at, byte option, IpAddress address)
        {
            to[at] = option;
            to[at + 1] = IpAddress.V4Bytes;
            address.WriteV4(to.Slice(at + 2));
            return at + 2 + IpAddress.V4Bytes;
        }

        // False when one does not fit.
        private static bool ReadOptions(ReadOnlySpan<byte> options, ref DhcpOffer offer, ref DhcpKind kind, ref byte overload)
        {
            var at = 0;
            while (at < options.Length && options[at] != End)
            {
                var option = options[at++];
                if (option == Pad)
                    continue;
                if (at == options.Length || options[at] > options.Length - at - 1)
                    return false;
                var value = options.Slice(at + 1, options[at]);
                at += 1 + value.Length;
                if (option == MessageType && value.Length == 1)
                    kind = (DhcpKind)value[0];
                else if (option == Overload && value.Length == 1)
                    overload = value[0];
                else if (option == Router && value.Length >= IpAddress.V4Bytes)
                    offer.Gateway = IpAddress.ReadV4(value);
                else if (option == NameServers)
                    offer.NameServers = ReadServers(value);
                else if (option == TimeServers)
                    offer.TimeServers = ReadServers(value);
                else if (value.Length == IpAddress.V4Bytes)
                    ReadNumber(option, Be.Read32(value), ref offer);
            }

            return true;
        }

        private static IpAddress[] ReadServers(ReadOnlySpan<byte> value)
        {
            var servers = new List<IpAddress>();
            for (var at = 0; at + IpAddress.V4Bytes <= value.Length && servers.Count < NetworkSubsystem.NamedServers.Most; at += IpAddress.V4Bytes)
            {
                var server = IpAddress.ReadV4(value.Slice(at));
                if (server.CanBeAnother && !servers.Contains(server))
                    servers.Add(server);
            }

            return servers.ToArray();
        }

        private static void ReadNumber(byte option, uint value, ref DhcpOffer offer)
        {
            switch (option)
            {
                case SubnetMask:
                    offer.PrefixLength = LengthOf(value);
                    break;
                case ServerIdentifier:
                    offer.Server = IpAddress.FromV4(value);
                    break;
                case LeaseTime:
                    offer.LeaseSeconds = value;
                    break;
                case RenewalTime:
                    offer.RenewalSeconds = value;
                    break;
                case RebindingTime:
                    offer.RebindingSeconds = value;
                    break;
            }
        }

        // -1 for a mask with holes.
        private static int LengthOf(uint mask)
        {
            var length = 0;
            while (length < 32 && (mask & (0x80000000 >> length)) != 0)
                length++;
            return length == 32 || mask << length == 0 ? length : -1;
        }
    }

    /// <summary>What a server gives. Nothing of it was checked but its form.</summary>
    internal struct DhcpOffer
    {
        public const uint Forever = uint.MaxValue;

        private const uint LeastSeconds = 60;
        private const int LeastPrefix = 1;
        private const int MostPrefix = 32;

        public IpAddress Address;
        public IpAddress Gateway;
        public IpAddress Server;
        public int PrefixLength;
        public uint LeaseSeconds;
        public uint RenewalSeconds;
        public uint RebindingSeconds;

        /// <summary>Null when it names none.</summary>
        public IpAddress[]? NameServers;

        /// <summary>The same for the time.</summary>
        public IpAddress[]? TimeServers;

        /// <summary>Whether a machine can use it.</summary>
        public readonly bool IsUsable
        {
            get
            {
                if (PrefixLength is < LeastPrefix or > MostPrefix || LeaseSeconds < LeastSeconds || !IsHost(Address) || !IsHost(Server))
                    return false;
                var prefix = IpPrefix.OfV4(Address, PrefixLength);
                return PrefixLength > 30 || (Address != prefix.Address && Address != prefix.Last);
            }
        }

        /// <summary>The gateway if it is on the cable, or none: another could not be reached.</summary>
        public readonly IpAddress UsableGateway =>
            IsHost(Gateway) && Gateway != Address && IpPrefix.OfV4(Address, PrefixLength).Contains(Gateway) ? Gateway : IpAddress.Any4;

        private static bool IsHost(IpAddress address) => address.V4 >> 24 != 0 && !address.IsLoopback && address.V4 >> 28 < 0xE;
    }
}
