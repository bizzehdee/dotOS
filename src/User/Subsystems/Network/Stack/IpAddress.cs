#nullable enable
using System;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>
    /// An address of either kind. One of IPv4 is held as IPv6 maps it (::ffff:a.b.c.d); such an address never comes from or goes to an
    /// IPv6 packet, so the two kinds cannot be mistaken for each other.
    /// </summary>
    internal readonly struct IpAddress : IEquatable<IpAddress>
    {
        public const int V4Bytes = 4;
        public const int V6Bytes = 16;

        private const ulong MappedPrefix = 0xFFFF;
        private const ulong CableGroup = 0xFF02000000000000;
        private const ulong SolicitedNodeGroup = 0x1FF000000;

        public static readonly IpAddress Any4 = FromV4(0);
        public static readonly IpAddress Broadcast4 = FromV4(0xFFFFFFFF);
        public static readonly IpAddress Loopback4 = FromV4(0x7F000001);
        public static readonly IpAddress Any6 = default;
        public static readonly IpAddress Loopback6 = new IpAddress(0, 1);

        /// <summary>Everybody on the cable.</summary>
        public static readonly IpAddress AllNodes = new IpAddress(CableGroup, 1);
        public static readonly IpAddress AllRouters = new IpAddress(CableGroup, 2);

        /// <summary>Those who want to know who listens to what (RFC 3810).</summary>
        public static readonly IpAddress GroupRouters = new IpAddress(CableGroup, 0x16);

        public IpAddress(ulong high, ulong low)
        {
            High = high;
            Low = low;
        }

        public ulong High { get; }

        public ulong Low { get; }

        public bool IsV4 => High == 0 && Low >> 32 == MappedPrefix;

        /// <summary>The first byte is the highest.</summary>
        public uint V4 => (uint)Low;

        public bool IsUnspecified => High == 0 && (Low == 0 || Low == MappedPrefix << 32);

        /// <summary>Of 127.0.0.0/8, or ::1.</summary>
        public bool IsLoopback => IsV4 ? V4 >> 24 == 127 : High == 0 && Low == 1;

        public bool IsMulticast => IsV4 ? V4 >> 28 == 0xE : High >> 56 == 0xFF;

        /// <summary>Whether it is one that another machine could have.</summary>
        public bool CanBeAnother => !IsLoopback && !IsMulticast && (IsV4 ? V4 >> 24 != 0 && this != Broadcast4 : High != 0);

        /// <summary>IPv6: only good on one cable, as the groups there.</summary>
        public bool IsLinkLocal => High >> 54 == 0x3FA || High >> 48 == CableGroup >> 48;

        /// <summary>Of fc00::/7: only good within an organisation or a home (RFC 4193).</summary>
        public bool IsUniqueLocal => High >> 57 == 0x7E;

        /// <summary>The group of those whose address ends as this one.</summary>
        public IpAddress SolicitedNode => new IpAddress(CableGroup, SolicitedNodeGroup | (Low & 0xFFFFFF));

        public static IpAddress FromV4(uint address) => new IpAddress(0, (MappedPrefix << 32) | address);

        public static IpAddress ReadV4(ReadOnlySpan<byte> from) => FromV4(Be.Read32(from));

        public void WriteV4(Span<byte> to) => Be.Write32(to, V4);

        public static IpAddress ReadV6(ReadOnlySpan<byte> from) =>
            new IpAddress(((ulong)Be.Read32(from) << 32) | Be.Read32(from.Slice(4)), ((ulong)Be.Read32(from.Slice(8)) << 32) | Be.Read32(from.Slice(12)));

        public void WriteV6(Span<byte> to)
        {
            Be.Write32(to, (uint)(High >> 32));
            Be.Write32(to.Slice(4), (uint)High);
            Be.Write32(to.Slice(8), (uint)(Low >> 32));
            Be.Write32(to.Slice(12), (uint)Low);
        }

        public bool Equals(IpAddress other) => High == other.High && Low == other.Low;

        public override bool Equals(object? other) => other is IpAddress address && Equals(address);

        public override int GetHashCode() => (High ^ Low).GetHashCode();

        public static bool operator ==(IpAddress left, IpAddress right) => left.Equals(right);

        public static bool operator !=(IpAddress left, IpAddress right) => !left.Equals(right);
    }
}
