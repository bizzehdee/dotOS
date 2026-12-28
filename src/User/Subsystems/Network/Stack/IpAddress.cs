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

        private const ulong MappedPrefix = 0xFFFF;

        public static readonly IpAddress Any4 = FromV4(0);
        public static readonly IpAddress Broadcast4 = FromV4(0xFFFFFFFF);
        public static readonly IpAddress Loopback4 = FromV4(0x7F000001);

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

        public static IpAddress FromV4(uint address) => new IpAddress(0, (MappedPrefix << 32) | address);

        public static IpAddress ReadV4(ReadOnlySpan<byte> from) => FromV4(Be.Read32(from));

        public void WriteV4(Span<byte> to) => Be.Write32(to, V4);

        public bool Equals(IpAddress other) => High == other.High && Low == other.Low;

        public override bool Equals(object? other) => other is IpAddress address && Equals(address);

        public override int GetHashCode() => (High ^ Low).GetHashCode();

        public static bool operator ==(IpAddress left, IpAddress right) => left.Equals(right);

        public static bool operator !=(IpAddress left, IpAddress right) => !left.Equals(right);
    }
}
